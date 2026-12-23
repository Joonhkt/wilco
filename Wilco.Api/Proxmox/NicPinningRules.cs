using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Why a card is not pinned automatically.</summary>
internal enum NicPinExclusion
{
    NoTool,
    Pending,
    Ovs,
    Management,
    Ambiguous,
    NameTaken
}

/// <summary>
///     Physical card to rename on a node (<paramref name="Slot" />: its place, "vmbr0/0" or "vmbr0/0/1" in a bond);
///     <see cref="Excluded" /> non-null: never touched automatically.
/// </summary>
internal sealed record NicPinChange(string Node, string From, string To, string Slot, NicPinExclusion? Excluded);

/// <summary>
///     Physical network card names aligned between nodes (pure core, tested; "Align names"). A card has the same role as another
///     when it holds the same place: same bridge (by its name), same position in its ports, and in a bond the same position among its
///     cards. For each place held on at least two nodes under several names, the target is a "nicN" name already in use (the most
///     widespread, that of pve-network-interface-pinning), otherwise the most widespread name (on a tie, the first in order). The name is pinned
///     by the Proxmox tool (PVE 9, one .link file per MAC address), effective on reboot. Never automatic: node without the tool
///     (PVE 8), pending network changes, OVS bridge, card that itself carries an address (management without a bridge: the node might not
///     come back), card with two places or two cards towards the same name, target name already taken on the node.
/// </summary>
internal static partial class NicPinningRules
{
    /// <summary>Command run on the node (through the SSH key, "nic-pin" subcommand), shown as is.</summary>
    public static string Command(string from, string to) => $"pve-network-interface-pinning generate --interface {from} --target-name {to}";

    /// <summary>Proposed changes, sorted by node then old name. <paramref name="withoutTool" />: nodes without the tool (PVE 8).</summary>
    public static IReadOnlyList<NicPinChange> Propose(IReadOnlyList<AlignmentNode> nodes, IReadOnlySet<string>? withoutTool = null)
    {
        if (nodes.Count < 2)
            return [];
        var places = nodes.ToDictionary(n => n.Node, Places, StringComparer.Ordinal);
        var changes = new List<NicPinChange>();
        foreach (var slot in places.Values.SelectMany(p => p.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var holders = places.Where(p => p.Value.ContainsKey(slot)).Select(p => (Node: p.Key, Card: p.Value[slot])).ToList();
            if (holders.Count < 2 || holders.Select(h => h.Card.Name).Distinct(StringComparer.Ordinal).Count() < 2)
                continue;
            var counts = holders.GroupBy(h => h.Card.Name, StringComparer.Ordinal).Select(g => (Name: g.Key, Count: g.Count())).ToList();
            var nic = counts.Where(c => NicName().IsMatch(c.Name)).ToList();
            var target = (nic.Count > 0 ? nic : counts).OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.Ordinal).First().Name;
            changes.AddRange(holders.Where(h => h.Card.Name != target).Select(h => new NicPinChange(h.Node, h.Card.Name, target, slot, null)));
        }

        var byNode = nodes.ToDictionary(n => n.Node, StringComparer.Ordinal);
        return changes.Select(c =>
        {
            var node = byNode[c.Node];
            var card = places[c.Node][c.Slot];
            var names = PveJson.Objects(node.Network).Select(i => Text(i, "iface")).OfType<string>().ToHashSet(StringComparer.Ordinal);
            NicPinExclusion? excluded =
                withoutTool?.Contains(c.Node) == true ? NicPinExclusion.NoTool
                : node.Pending ? NicPinExclusion.Pending
                : card.Ovs ? NicPinExclusion.Ovs
                : card.Addressed ? NicPinExclusion.Management
                : places[c.Node].Values.Count(p => p.Name == c.From) > 1 || changes.Count(o => o.Node == c.Node && o.To == c.To) > 1 ? NicPinExclusion.Ambiguous
                : names.Contains(c.To) ? NicPinExclusion.NameTaken
                : null;
            return c with { Excluded = excluded };
        }).OrderBy(c => c.Node, StringComparer.Ordinal).ThenBy(c => c.From, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    ///     Requested nodes checked against the proposal read again: each one must have at least one card to pin (the excluded ones stay as
    ///     they are). Returns, per node in the requested order, the retained cards, or the refusals.
    /// </summary>
    public static (IReadOnlyList<(string Node, IReadOnlyList<NicPinChange> Cards)> Accepted, IReadOnlyList<string> Refusals) Validate(
        IReadOnlyList<NicPinChange> proposal, IReadOnlyList<string> nodes)
    {
        if (nodes.Count == 0)
            return ([], [Messages.NetworkAlign_NothingChosen]);
        var accepted = new List<(string, IReadOnlyList<NicPinChange>)>();
        var refusals = new List<string>();
        foreach (var node in nodes.Distinct(StringComparer.Ordinal))
        {
            var cards = proposal.Where(c => c.Node == node && c.Excluded is null).ToList();
            if (cards.Count == 0)
                refusals.Add(F(Messages.NicPin_Refused_Nothing, node));
            else
                accepted.Add((node, cards));
        }

        return refusals.Count > 0 ? ([], refusals) : (accepted, []);
    }

    /// <summary>Text of an exclusion (current language).</summary>
    public static string Reason(NicPinExclusion exclusion, string target) => exclusion switch
    {
        NicPinExclusion.NoTool => Messages.NicPin_Excluded_NoTool,
        NicPinExclusion.Pending => Messages.NetworkAlign_Excluded_Pending,
        NicPinExclusion.Ovs => Messages.NetworkAlign_Excluded_Ovs,
        NicPinExclusion.Management => Messages.NicPin_Excluded_Management,
        NicPinExclusion.Ambiguous => Messages.NetworkAlign_Excluded_Ambiguous,
        _ => F(Messages.NetworkAlign_Excluded_Taken, target)
    };

    /// <summary>True when the network read again after the reboot carries the card under its new name, and no longer under the old one.</summary>
    public static bool Renamed(JsonElement network, string from, string to) => NetworkAlignmentRules.Applied(network, from, to);

    /// <summary>Major version of Proxmox VE read from GET /nodes/{node}/version ("9.0.10" → 9); null if unreadable.</summary>
    public static int? PveMajor(JsonElement version) =>
        version.ValueKind == JsonValueKind.Object && Text(version, "version") is { } text && text.Split('.')[0] is var major
        && int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>
    ///     Lines of "nic-pin-check": tool present ("tool=1"), pinned names ("pinned=name") and, among them, those pinned on a MAC address
    ///     missing from the node ("stale=name", stale pinning, e.g. installer of a cloned node).
    /// </summary>
    public static (bool Tool, IReadOnlyList<string> Pinned, IReadOnlyList<string> Stale) Check(IEnumerable<string> lines)
    {
        var list = lines.Select(l => l.Trim()).ToList();
        List<string> Values(string key) => [.. list.Where(l => l.StartsWith(key, StringComparison.Ordinal)).Select(l => l[key.Length..])];
        return (list.Contains("tool=1"), Values("pinned="), Values("stale="));
    }

    /// <summary>Note of the proposal when the target name is already pinned on a missing card (its MAC will be corrected); null otherwise.</summary>
    public static string? StaleNote(IReadOnlyList<string> stale, string to) =>
        stale.Contains(to) ? F(Messages.NicPin_Stale, to) : null;

    /// <summary>Message of a rollback: "nothing to undo" when the script had nothing to put back ("nothing=").</summary>
    public static string UndoMessage(string output, string from, string to) =>
        F(output.Contains("nothing=", StringComparison.Ordinal) ? Messages.NicPin_NothingToUndo : Messages.NicPin_Undone, from, to);

    /// <summary>Target names still pinned after a rollback, excluding an earlier stale pinning (put back as is, never removed).</summary>
    public static IReadOnlyList<string> StillPinned(IEnumerable<string> lines, IEnumerable<string> targets)
    {
        var (_, pinned, stale) = Check(lines);
        return [.. targets.Where(t => pinned.Contains(t) && !stale.Contains(t)).Distinct(StringComparer.Ordinal)];
    }

    // ------------------------------------------------------------------ lecture

    private sealed record Card(string Name, bool Ovs, bool Addressed);

    /// <summary>Physical cards of a node's bridges, by place ("bridge/position", "bridge/position/position in the bond").</summary>
    private static Dictionary<string, Card> Places(AlignmentNode node)
    {
        var items = PveJson.Objects(node.Network).ToList();
        var byName = items.Where(i => Text(i, "iface") is not null).GroupBy(i => Text(i, "iface")!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var places = new Dictionary<string, Card>(StringComparer.Ordinal);
        foreach (var bridge in items)
        {
            var type = Text(bridge, "type");
            if (type is not ("bridge" or "OVSBridge") || Text(bridge, "iface") is not { } name)
                continue;
            var ovs = type == "OVSBridge";
            var ports = NodeParsers.PortNames(Text(bridge, ovs ? "ovs_ports" : "bridge_ports")).ToList();
            for (var i = 0; i < ports.Count; i++)
            {
                if (!byName.TryGetValue(ports[i], out var port))
                    continue;
                if (Text(port, "type") == "eth")
                    places[$"{name}/{i}"] = new Card(ports[i], ovs, Carries(ports[i], port));
                else if (Text(port, "type") is ("bond" or "OVSBond") and var bondType)
                {
                    var slaves = NodeParsers.PortNames(Text(port, bondType == "bond" ? "slaves" : "ovs_bonds")).ToList();
                    for (var j = 0; j < slaves.Count; j++)
                    {
                        if (byName.TryGetValue(slaves[j], out var slave) && Text(slave, "type") == "eth")
                            places[$"{name}/{i}/{j}"] = new Card(slaves[j], ovs || bondType == "OVSBond", Carries(slaves[j], slave));
                    }
                }
            }
        }

        return places;

        // The card, or one of its VLAN subinterfaces ("card.N"), carries an address: never pinned automatically.
        bool Carries(string card, JsonElement item) =>
            Addressed(item) || byName.Any(b => b.Key.StartsWith(card + ".", StringComparison.Ordinal) && Addressed(b.Value));
    }

    private static readonly string[] _AddressFields = ["cidr", "address", "gateway", "cidr6", "address6", "gateway6"];

    private static bool Addressed(JsonElement card) => _AddressFields.Any(k => Text(card, k) is { Length: > 0 });

    [GeneratedRegex("^nic[0-9]+$")]
    private static partial Regex NicName();


    private static string? Text(JsonElement item, string name) => NodeParsers.Text(item, name);
}
