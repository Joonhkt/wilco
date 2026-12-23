using Entities.Models;

namespace Entities.Services;

/// <summary>
///     QEMU agent in new VMs (pure core): New VM from a Linux cloud-init template adds the agent snippet
///     (<see cref="NodeSshRules.AgentSnippet" />) as "cicustom: vendor=", when the setting "Templates: snippet storage" is
///     filled in. A storage that does not accept snippets on the node is reported in the window; creation is never blocked.
/// </summary>
public static class AgentSnippetRules
{
    /// <summary>Proxmox content type of snippets.</summary>
    public const string Content = "snippets";

    /// <summary>Volume of the snippet on this storage: "local:snippets/wilco-agent.yaml".</summary>
    public static string Volume(string storage) => $"{storage}:{Content}/{NodeSshRules.AgentSnippetFile}";

    /// <summary>The setting is filled in and the template is a Linux one (Windows: cloudbase-init, no packages): the snippet is requested.</summary>
    public static bool Applies(string? storage, CloudTemplateDto template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return !string.IsNullOrWhiteSpace(storage) && !template.Windows;
    }

    /// <summary>The storage exists on the node, is active, and takes the "snippets" content.</summary>
    public static bool Accepts(string storage, string node, IEnumerable<StorageSummary> storages) =>
        storages.Any(s => s.Node == node && s.Storage == storage && s.Active
                          && s.Accepts(Content));

    /// <summary>Nodes where the configured storage does not take snippets (missing, inactive or without that content); empty without the setting.</summary>
    public static IReadOnlyList<string> NodesWithout(string? storage, IEnumerable<string> nodes, IReadOnlyList<StorageSummary> storages) =>
        string.IsNullOrWhiteSpace(storage) ? [] : [.. nodes.Where(n => !Accepts(storage.Trim(), n, storages)).Order(StringComparer.Ordinal)];

    /// <summary>
    ///     New VM: say that the agent will not be installed? Yes for a Linux template chosen on a node where the configured storage does not take
    ///     snippets (<see cref="NodesWithout" />); never without the setting, without a template or for Windows.
    /// </summary>
    public static bool Warns(string? storage, IReadOnlyList<string> missingOn, CloudTemplateDto? template, string? node) =>
        template is not null && Applies(storage, template) && node is not null && missingOn.Contains(node, StringComparer.Ordinal);

    /// <summary>
    ///     "cicustom" value with the snippet as vendor, the other parts kept (user=, network=, meta=); null when nothing changes
    ///     (a vendor already set, by the template or by hand, is never replaced).
    /// </summary>
    public static string? Cicustom(string? existing, string storage)
    {
        var parts = TextRules.CommaList(existing);
        if (parts.Any(p => p.StartsWith("vendor=", StringComparison.Ordinal)))
            return null;
        return string.Join(',', [.. parts, "vendor=" + Volume(storage)]);
    }

    /// <summary>Proxmox storage types that accept snippets: directory, NFS, CephFS.</summary>
    public static readonly IReadOnlyList<string> SnippetTypes = ["dir", "nfs", "cephfs"];

    private static bool Has(string content) => content.Split(',', StringSplitOptions.TrimEntries).Contains(Content, StringComparer.Ordinal);

    /// <summary>
    ///     Node recommended by the wizard: it keeps its place if it takes snippets; otherwise the first online node that takes them becomes
    ///     the recommended one (a recommended node without snippets would block the agent); no node takes them: nothing changes.
    /// </summary>
    public static IReadOnlyList<NewVmNodeDto> PreferSnippets(IReadOnlyList<NewVmNodeDto> nodes, IReadOnlyCollection<string> snippetNodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(snippetNodes);
        if (snippetNodes.Count == 0 || nodes.Any(n => n.Recommended && snippetNodes.Contains(n.Name)))
            return nodes;
        var pick = nodes.FirstOrDefault(n => snippetNodes.Contains(n.Name) && n.Online && n.Maintenance is null) ?? nodes.FirstOrDefault(n => snippetNodes.Contains(n.Name));
        return pick is null ? nodes : [.. nodes.Select(n => n with { Recommended = n.Name == pick.Name })];
    }

    /// <summary>
    ///     Storage offered by "Allow snippets" on this node: the configured storage if it is active there, of a type that accepts them and
    ///     still without them; without the setting, the first active one of such a type (already with snippets, then shared, then by name).
    ///     Null: nothing to offer.
    /// </summary>
    public static string? AllowCandidate(string? setting, string node, IEnumerable<StorageSummary> storages)
    {
        var onNode = storages.Where(s => s.Node == node && s.Active && SnippetTypes.Contains(s.Type, StringComparer.Ordinal)).ToList();
        if (!string.IsNullOrWhiteSpace(setting))
            return onNode.FirstOrDefault(s => s.Storage == setting.Trim()) is { } set && !Has(set.Content) ? set.Storage : null;
        return onNode.OrderBy(s => Has(s.Content) ? 0 : 1).ThenBy(s => s.Shared ? 0 : 1).ThenBy(s => s.Storage, StringComparer.Ordinal).FirstOrDefault()?.Storage;
    }

    /// <summary>Storage content with "snippets" added (the others kept, in order); null if it is already there.</summary>
    public static string? WithSnippets(string? content)
    {
        var parts = TextRules.CommaList(content);
        return parts.Contains(Content, StringComparer.Ordinal) ? null : string.Join(',', [.. parts, Content]);
    }
}
