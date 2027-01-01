using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     VMs that a person does not see, in what is shown to them of a maintenance of their node (pure core): never named, only counted
///     ("3 other VMs") or replaced in a text by "another VM". The number of a masked VM followed or preceded by its name in brackets
///     ("web01 (101)", "101 (web01)") disappears with it. A common name ("test") may mask a bit too much: never too little. Also the nodes
///     outside their scope and their addresses ("another node"), in any raw Proxmox text.
/// </summary>
public sealed class GuestMask
{
    private readonly HashSet<int> _Ids;
    private readonly HashSet<string> _Names;
    private readonly Regex? _Pattern;
    private readonly Regex? _NodePattern;

    private GuestMask(IReadOnlyCollection<(int VmId, string Name)> hidden, IReadOnlyCollection<string> nodeTerms,
        IReadOnlyCollection<(int VmId, string Name)>? pastNames = null)
    {
        if (nodeTerms.Count > 0)
        {
            // Whole name or address: "pve-demo3" not in "pve-demo30", "192.0.2.1" not in "192.0.2.13".
            var terms = nodeTerms.OrderByDescending(t => t.Length).Select(Regex.Escape);
            _NodePattern = new Regex($@"(?<![\w.-])(?:{string.Join('|', terms)})(?![\w-]|\.\d)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        }

        _Ids = [.. hidden.Select(h => h.VmId)];
        // Past names (VM deleted, renamed, number reused): masked in texts, never counted nor taken for a masked VM (live number of its own).
        var named = hidden.Concat(pastNames ?? []).ToList();
        _Names = new HashSet<string>(named.Select(h => h.Name).Where(n => !string.IsNullOrWhiteSpace(n)), StringComparer.Ordinal);
        if (_Names.Count == 0)
            return;
        // Long forms first ("name (number)" before "name"); a name is only recognized whole (not "web01" in "web010").
        var forms = named.Where(h => !string.IsNullOrWhiteSpace(h.Name))
            .SelectMany(h => new[] { $"{h.Name} ({h.VmId})", $"{h.VmId} ({h.Name})", h.Name })
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(f => f.Length)
            .Select(Regex.Escape);
        _Pattern = new Regex($@"(?<![\w-])(?:{string.Join('|', forms)})(?![\w-])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }

    /// <summary>Nothing to mask: the person sees the whole datacenter.</summary>
    public static GuestMask None { get; } = new([], []);

    /// <summary>Mask of the given VMs (number, name), and of the given nodes (names and addresses) if there are any.</summary>
    public static GuestMask Of(IEnumerable<(int VmId, string Name)> hidden, IEnumerable<string>? nodeTerms = null,
        IEnumerable<(int VmId, string Name)>? pastNames = null)
    {
        ArgumentNullException.ThrowIfNull(hidden);
        var list = hidden.ToList();
        var terms = (nodeTerms ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        var past = (pastNames ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList();
        return list.Count == 0 && terms.Count == 0 && past.Count == 0 ? None : new GuestMask(list, terms, past);
    }

    /// <summary>
    ///     Mask of what they read from a datacenter (tasks, logs, jobs): nothing with the whole datacenter; otherwise the VMs they do not see,
    ///     and the nodes that are neither their member nodes nor the host of a VM they see, with their address.
    ///     <paramref name="alsoSeen" />: VMs seen in addition (those of a customer, those they chose for their action);
    ///     <paramref name="nodesOnly" />: only the nodes and their addresses (their own actions: the VMs they name there are theirs).
    ///     <paramref name="askedNodes" />: nodes they typed; neither theirs nor hosts of a VM they see, masked too, whether they exist or not:
    ///     "Node "pve-zzz" unknown" can no longer be told apart from "Node "another node" unknown".
    ///     <paramref name="pastNames" />: names that a VM of the datacenter has borne (deleted outside wilco, renamed, number reused);
    ///     allowlist: only the name of a VM they see today stays readable, any other name from the history becomes "another VM".
    /// </summary>
    public static GuestMask For(AccessScope read, string datacenterId, IEnumerable<NodeSummary> nodes, IEnumerable<GuestSummary> guests,
        IReadOnlySet<int>? alsoSeen = null, bool nodesOnly = false, IEnumerable<string>? askedNodes = null, IEnumerable<(int VmId, string Name)>? pastNames = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(guests);
        if (read.CoversDatacenter(datacenterId))
            return None;
        var all = guests.ToList();
        var seen = all.Where(g => read.CoversGuest(datacenterId, g.VmId, g.Pool) || (alsoSeen?.Contains(g.VmId) ?? false)).ToList();
        var hosts = seen.Select(g => g.Node).ToHashSet(StringComparer.Ordinal);
        var hiddenNodes = nodes.Where(n => !read.CoversNode(datacenterId, n.Name) && !hosts.Contains(n.Name)).ToList();
        var asked = (askedNodes ?? []).SelectMany(n => new[] { n, n.Trim() }).Where(n => !read.CoversNode(datacenterId, n) && !hosts.Contains(n));
        var seenNames = seen.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        return Of(nodesOnly ? [] : all.Except(seen).Select(g => (g.VmId, g.Name)), hiddenNodes.SelectMany(n => new[] { n.Name, n.Ip ?? "" }).Concat(asked),
            nodesOnly ? null : (pastNames ?? []).Where(p => !seenNames.Contains(p.Name)));
    }

    public bool IsEmpty => _Ids.Count == 0 && _NodePattern is null && _Pattern is null;

    /// <summary>
    ///     Typed nodes to mask in a returned message; none when the message has already masked the value before inserting it ("another node"),
    ///     otherwise a word of the template ("removed from the cluster") would be taken for the typed name.
    /// </summary>
    public static IReadOnlyCollection<string>? AskedIn(string? message, IReadOnlyCollection<string>? asked) =>
        asked is not { Count: > 0 } || (message is not null && (message.Contains(Messages.Maintenance_Hidden_Node, StringComparison.Ordinal)
                                                              || message.Contains(HiddenNodeTail, StringComparison.Ordinal))) ? null : asked;

    /// <summary>Fixed rest of the message "node unknown or outside your rights", after the datacenter name: it never quotes the input.</summary>
    private static string HiddenNodeTail
    {
        get
        {
            var template = Messages.Noeuds_Error_NotFoundOrHidden;
            return template[(template.IndexOf("{0}", StringComparison.Ordinal) + 3)..];
        }
    }

    /// <summary>Masked VM (by its number).</summary>
    public bool Hides(int vmId) => _Ids.Contains(vmId);

    /// <summary>Name of a masked VM, as is (badge of a check).</summary>
    public bool HidesName(string? name) => name is not null && _Names.Contains(name);

    /// <summary>Does the text name a masked VM?</summary>
    public bool Names(string? text) =>
        !string.IsNullOrEmpty(text) && ((_Pattern?.IsMatch(text) ?? false) || (_NodePattern?.IsMatch(text) ?? false));

    /// <summary>Does the text hold the number of a masked VM on its own ("…:qmigrate:102:", "/vms/102", "qm stop 102")?</summary>
    public bool MentionsNumber(string? text) => !string.IsNullOrEmpty(text) && _Number.Matches(text).Any(HidesNumber);

    /// <summary>Text of a masked step: like <see cref="Text(string)" />, and the number of a masked VM alone also becomes "another VM".</summary>
    public string TextWithoutNumbers(string text) => _Number.Replace(Text(text), m => HidesNumber(m) ? Messages.Maintenance_Hidden_Guest : m.Value);

    private static readonly Regex _Number = new(@"(?<![\w.])[0-9]{1,9}(?!\w|\.[0-9])", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private bool HidesNumber(Match number) => _Ids.Contains(int.Parse(number.ValueSpan, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Text where each masked VM becomes "another VM", each masked node (name or address) "another node".</summary>
    public string Text(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
            return text;
        var shown = _NodePattern is null ? text : _NodePattern.Replace(text, Messages.Maintenance_Hidden_Node);
        return _Pattern is null ? shown : _Pattern.Replace(shown, Messages.Maintenance_Hidden_Guest);
    }

    /// <summary>Like <see cref="Text(string)" />, null kept.</summary>
    public string? TextOrNull(string? text) => text is null ? null : Text(text);

    /// <summary>Per-language texts of a label kept in the database: each one masked.</summary>
    public IReadOnlyDictionary<string, string>? Texts(IReadOnlyDictionary<string, string>? texts) =>
        texts is null || (_Pattern is null && _NodePattern is null) ? texts : texts.ToDictionary(t => t.Key, t => Text(t.Value), StringComparer.Ordinal);

    /// <summary>"1 other VM", "3 other VMs".</summary>
    public static string Others(int count) => count == 1 ? Messages.Maintenance_Hidden_One : F(Messages.Maintenance_Hidden_Many, count);
}
