using System.Globalization;
using System.Text.Json;

namespace Wilco.Api.Proxmox;

/// <summary>Why the removal of a corosync link is refused.</summary>
internal enum CorosyncRemoval
{
    /// <summary>Link 0 is never removed by {app}.</summary>
    Link0,

    /// <summary>Lien inconnu de corosync.conf.</summary>
    Unknown,

    /// <summary>Last reachable link: without it, corosync has no network left.</summary>
    LastReachable
}

/// <summary>
///     Corosync link changed or removed, pure core. Invariants: link 0 is never touched; an address changes for one node only per write
///     (one node at a time); only the "ringN_addr" / "linkN_addr" lines (N from 1 to 7), the "interface { linknumber: N }" block and its
///     "knet_link_priority" change, with config_version +1; nothing else is rewritten. The SSH key script
///     ("corosync-link-edit") checks everything again before writing.
/// </summary>
internal static partial class CorosyncLinkRules
{
    /// <summary>Highest knet priority accepted (Proxmox: 0 to 255).</summary>
    public const int MaxPriority = 255;

    private sealed class Shape
    {
        public int? Version;
        public int VersionLine = -1;
        public string TotemIndent = "  ";
        public int TotemClose = -1;
        public int LastInterfaceClose = -1;
        public readonly List<(string? Name, Dictionary<int, int> Addresses)> Nodes = [];
        public readonly List<(int Start, int End, int? Link, int LinkLine, int PriorityLine)> Interfaces = [];
    }

    /// <summary>corosync.conf as lines, without the final line ending (kept apart, like <see cref="AddLink" />).</summary>
    private static (string[] Lines, string Newline, bool EndsWithNewline) Split(string conf)
    {
        var newline = conf.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = conf.Replace("\r\n", "\n", StringComparison.Ordinal);
        var ends = normalized.EndsWith('\n');
        return ((ends ? normalized[..^1] : normalized).Split('\n'), newline, ends);
    }

    /// <summary>Shape of corosync.conf: nodes and their address lines, totem interface blocks, config_version; null if malformed.</summary>
    private static Shape? Read(string[] lines)
    {
        var shape = new Shape();
        var path = new List<string>();
        (string? Name, Dictionary<int, int> Addresses)? node = null;
        (int Start, int? Link, int LinkLine, int PriorityLine)? iface = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var text = lines[i].Trim();
            if (text.EndsWith('{'))
            {
                path.Add(text.TrimEnd('{').Trim());
                if (Is(path, "nodelist", "node"))
                    node = (null, new Dictionary<int, int>());
                if (Is(path, "totem", "interface"))
                    iface = (i, null, -1, -1);
                continue;
            }
            if (text == "}")
            {
                if (path.Count == 0)
                    return null;
                if (Is(path, "nodelist", "node") && node is { } n)
                    shape.Nodes.Add(n);
                if (Is(path, "totem", "interface") && iface is { } f)
                {
                    shape.Interfaces.Add((f.Start, i, f.Link, f.LinkLine, f.PriorityLine));
                    shape.LastInterfaceClose = i;
                }
                if (Is(path, "totem"))
                    shape.TotemClose = i;
                path.RemoveAt(path.Count - 1);
                continue;
            }
            var (key, value) = KeyValue(text);
            if (Is(path, "nodelist", "node") && node is { } current)
            {
                if (key == "name")
                    node = current with { Name = value };
                else if (LinkKey().Match(key) is { Success: true } m && !current.Addresses.TryAdd(m.Groups[1].Value[0] - '0', i))
                    return null;
            }
            else if (Is(path, "totem", "interface") && iface is { } f)
            {
                if (key == "linknumber" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                    iface = f with { Link = number, LinkLine = i };
                else if (key == "knet_link_priority")
                    iface = f with { PriorityLine = i };
            }
            else if (Is(path, "totem") && key == "config_version" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var v))
            {
                shape.Version = v;
                shape.VersionLine = i;
                shape.TotemIndent = Indent(lines[i]);
            }
        }
        return path.Count != 0 || shape.Version is null || shape.TotemClose < 0 || shape.Nodes.Any(n => n.Name is null) ? null : shape;
    }

    /// <summary>Links declared by at least one node (0 included), in order.</summary>
    public static IReadOnlyList<int> Links(string conf) =>
        Read(Split(conf).Lines) is { } shape ? [.. shape.Nodes.SelectMany(n => n.Addresses.Keys).Distinct().Order()] : [];

    /// <summary>Knet priority of the link (knet_link_priority of its interface block); null: absent (corosync default).</summary>
    public static int? Priority(string conf, int link)
    {
        var (lines, _, _) = Split(conf);
        if (Read(lines) is not { } shape || shape.Interfaces.Where(i => i.Link == link).ToList() is not [{ PriorityLine: >= 0 } f])
            return null;
        return int.TryParse(KeyValue(lines[f.PriorityLine].Trim()).Value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null;
    }

    /// <summary>
    ///     Address of link <paramref name="link" /> (1 to 7) of ONE node replaced by <paramref name="address" />, key (ring or link) and
    ///     indentation kept, config_version +1. Null: link 0, node not found or without that link, identical address, malformed file.
    /// </summary>
    public static CorosyncEdit? SetAddress(string conf, int link, string node, string address)
    {
        if (link is < 1 or > 7 || string.IsNullOrWhiteSpace(address) || address.Any(char.IsWhiteSpace))
            return null;
        var (lines, newline, ends) = Split(conf);
        if (Read(lines) is not { } shape || shape.Nodes.Where(n => n.Name == node).ToList() is not [var target]
            || !target.Addresses.TryGetValue(link, out var at))
            return null;
        var key = KeyValue(lines[at].Trim()).Key;
        if (KeyValue(lines[at].Trim()).Value == address)
            return null;
        lines[at] = $"{Indent(lines[at])}{key}: {address}";
        return Bump(lines, shape, newline, ends);
    }

    /// <summary>
    ///     Knet priority of link <paramref name="link" /> (1 to 7) set (0 to 255), or removed (null). Missing interface block: added after the
    ///     last one. Null: link 0, priority out of range, nothing changes, malformed file.
    /// </summary>
    public static CorosyncEdit? SetPriority(string conf, int link, int? priority)
    {
        if (link is < 1 or > 7 || priority is < 0 or > MaxPriority)
            return null;
        var (lines, newline, ends) = Split(conf);
        if (Read(lines) is not { } shape || !shape.Nodes.Any(n => n.Addresses.ContainsKey(link)))
            return null;
        var list = lines.ToList();
        var text = priority?.ToString(CultureInfo.InvariantCulture);
        if (shape.Interfaces.Where(i => i.Link == link).ToList() is [{ LinkLine: >= 0 } f])
        {
            var indent = Indent(lines[f.LinkLine]);
            if (f.PriorityLine >= 0)
            {
                if (KeyValue(lines[f.PriorityLine].Trim()).Value == text)
                    return null;
                if (text is null)
                    list.RemoveAt(f.PriorityLine);
                else
                    list[f.PriorityLine] = $"{indent}knet_link_priority: {text}";
            }
            else if (text is null)
                return null;
            else
                list.Insert(f.LinkLine + 1, $"{indent}knet_link_priority: {text}");
        }
        else if (text is null)
            return null;
        else
        {
            var t = shape.TotemIndent;
            var anchor = shape.LastInterfaceClose >= 0 ? shape.LastInterfaceClose + 1 : shape.TotemClose;
            list.InsertRange(anchor, [$"{t}interface {{", $"{t}{t}linknumber: {link}", $"{t}{t}knet_link_priority: {text}", $"{t}}}"]);
        }
        return Bumped(list, newline, ends);
    }

    /// <summary>
    ///     Link <paramref name="link" /> (1 to 7) removed: its address line on every node and its interface block, config_version +1, in a
    ///     single write (corosync requires the same number of links on all nodes). Null: link 0, missing link, a node that would have no
    ///     address left, malformed file.
    /// </summary>
    public static CorosyncEdit? RemoveLink(string conf, int link)
    {
        if (link is < 1 or > 7)
            return null;
        var (lines, newline, ends) = Split(conf);
        if (Read(lines) is not { } shape || !shape.Nodes.Any(n => n.Addresses.ContainsKey(link))
            || shape.Nodes.Any(n => n.Addresses.Keys.All(k => k == link)))
            return null;
        var drop = new HashSet<int>(shape.Nodes.Where(n => n.Addresses.ContainsKey(link)).Select(n => n.Addresses[link]));
        foreach (var f in shape.Interfaces.Where(f => f.Link == link))
            for (var i = f.Start; i <= f.End; i++)
                drop.Add(i);
        var list = lines.Where((_, i) => !drop.Contains(i)).ToList();
        var versionAt = shape.VersionLine - drop.Count(d => d < shape.VersionLine);
        list[versionAt] = $"{shape.TotemIndent}config_version: {shape.Version + 1}";
        return new CorosyncEdit(string.Join(newline, list) + (ends ? newline : ""), shape.Version!.Value, shape.Version.Value + 1);
    }

    /// <summary>
    ///     Refusal to remove <paramref name="link" />: link 0, unknown link, or no other link left that is reachable from all nodes
    ///     (<paramref name="reachable" />: number of reachable nodes per link, null if it was not read). Null: the removal can be done.
    /// </summary>
    public static CorosyncRemoval? RemovalRefusal(int link, IReadOnlyCollection<int> links, IReadOnlyDictionary<int, int?> reachable, int nodes)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(reachable);
        if (link == 0)
            return CorosyncRemoval.Link0;
        if (!links.Contains(link))
            return CorosyncRemoval.Unknown;
        // Another link must connect all nodes, read just now: an unreadable state counts as unreachable (caution).
        return links.Any(l => l != link && reachable.GetValueOrDefault(l) is { } count && count >= nodes) ? null : CorosyncRemoval.LastReachable;
    }

    /// <summary>
    ///     Order of the writes of an address change: only the nodes whose address changes, by name; each tuple (node, old,
    ///     new) is also used for the rollback (in reverse order).
    /// </summary>
    public static IReadOnlyList<(string Node, string Old, string New)> Changes(IReadOnlyDictionary<string, string> current, IReadOnlyDictionary<string, string> wanted)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(wanted);
        return [.. wanted.Where(w => current.TryGetValue(w.Key, out var old) && !string.Equals(old, w.Value.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => (w.Key, current[w.Key], w.Value.Trim()))];
    }

    /// <summary>
    ///     Rollback of a removal: the previous text (<paramref name="before" />) with the config_version that follows today's
    ///     (<paramref name="current" />), so that corosync reloads it. Null: one of the two is malformed.
    /// </summary>
    public static CorosyncEdit? Restore(string before, string current)
    {
        var (now, _, _) = Split(current);
        var (lines, newline, ends) = Split(before);
        if (Read(now) is not { Version: { } version } || Read(lines) is not { } shape)
            return null;
        lines[shape.VersionLine] = $"{shape.TotemIndent}config_version: {version + 1}";
        return new CorosyncEdit(string.Join(newline, lines) + (ends ? newline : ""), version, version + 1);
    }

    /// <summary>"saved=/root/wilco-corosync.conf.123" from the script output: the copy to put back by hand if everything fails.</summary>
    public static string? Saved(string? output) =>
        (output ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("saved=", StringComparison.Ordinal))?["saved=".Length..];

    /// <summary>
    ///     Nodes reachable on link <paramref name="link" />: those that declare it, online, with no broken link seen from them or towards them
    ///     (corosync-cfgtool -s of each node). Null: a node of the link was not read (caution: nothing is assumed reachable).
    /// </summary>
    public static int? Reachable(int link, IReadOnlyCollection<string> withLink, IReadOnlyDictionary<string, string> outputs,
        IReadOnlyDictionary<int, string> names, IReadOnlySet<string> online)
    {
        ArgumentNullException.ThrowIfNull(withLink);
        if (withLink.Any(n => !outputs.ContainsKey(n)))
            return null;
        var down = CorosyncRules.DownLinks(outputs, names, online).Where(d => d.Link == link).SelectMany(d => d.Peers.Append(d.Node)).ToHashSet(StringComparer.Ordinal);
        return withLink.Count(n => online.Contains(n) && !down.Contains(n));
    }

    /// <summary>
    ///     Knet priority of each link read from GET /cluster/config/totem ("interface" as an object indexed by number, or as an array); a link
    ///     without priority is null.
    /// </summary>
    public static IReadOnlyDictionary<int, int?> Priorities(JsonElement totem)
    {
        var result = new Dictionary<int, int?>();
        if (totem.ValueKind != JsonValueKind.Object || !totem.TryGetProperty("interface", out var interfaces))
            return result;
        var items = interfaces.ValueKind switch
        {
            JsonValueKind.Object => interfaces.EnumerateObject().Select(p => p.Value),
            JsonValueKind.Array => interfaces.EnumerateArray(),
            _ => []
        };
        foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
            if (NodeParsers.Number(item, "linknumber") is { } link and >= 0 and <= 7)
                result[(int)link] = NodeParsers.Number(item, "knet_link_priority") is { } p and >= 0 and <= MaxPriority ? (int)p : null;
        return result;
    }

    /// <summary>Quorum holds as before: quorate and at least as many votes present (a lost node = rollback).</summary>
    public static bool QuorumHeld(bool? quorate, int presentAfter, int presentBefore) => quorate == true && presentAfter >= presentBefore;

    private static CorosyncEdit Bump(string[] lines, Shape shape, string newline, bool ends)
    {
        lines[shape.VersionLine] = $"{shape.TotemIndent}config_version: {shape.Version + 1}";
        return new CorosyncEdit(string.Join(newline, lines) + (ends ? newline : ""), shape.Version!.Value, shape.Version.Value + 1);
    }

    private static CorosyncEdit? Bumped(List<string> list, string newline, bool ends)
    {
        var array = list.ToArray();
        return Read(array) is { } shape ? Bump(array, shape, newline, ends) : null;
    }

    private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];
}
