using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Sensitive actions: storage": settings of an edited storage (what is omitted keeps its value, like the
///     prefilled window), preview and identifier of the prune according to the rule, shares of an SMB server. Never a copied password.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>"Edit" a storage: the current configuration, each given value replacing it (empty list of nodes: all).</summary>
    public static StorageEditRequest StorageEdit(StorageEditFormDto current, IReadOnlyList<string>? content, IReadOnlyList<string>? nodes, bool? enabled,
        string? retention)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new StorageEditRequest
        {
            Content = content is null ? current.Content : Cleaned(content),
            Nodes = nodes is null ? current.Nodes : Cleaned(nodes),
            Enabled = enabled ?? current.Enabled,
            Retention = string.IsNullOrWhiteSpace(retention) ? current.Retention : retention.Trim()
        };
    }

    /// <summary>
    ///     Identifier of the preview of the prune: derived from what the preview shows (rule, nodes, removed and protected backups, VMs); it changes
    ///     as soon as a backup arrives or the rule changes, and the tool then refuses to prune.
    /// </summary>
    public static string StoragePurgePreviewId(string datacenterId, StoragePurgePreviewDto preview) => StoragePurgeRules.PreviewId(datacenterId, preview);

    /// <summary>Prune not run yet: the preview (stale or not seen yet), then the identifier to give back to prune.</summary>
    public static string StoragePurgeAsk(string datacenterId, StoragePurgePreviewDto preview, bool stale, int limit)
    {
        ArgumentNullException.ThrowIfNull(preview);
        // Nothing to prune (no rule, nothing to delete): the preview alone, without a previewId to give back.
        if (preview.Refusal is not null)
            return StoragePurgePreview(preview, limit);
        return string.Format(C, stale ? Messages.Mcp_SStockage_PurgeStale : Messages.Mcp_SStockage_PurgePreview, StoragePurgePreviewId(datacenterId, preview))
               + Environment.NewLine + StoragePurgePreview(preview, limit);
    }

    /// <summary>Shares of an SMB server seen from a node: one line per share.</summary>
    public static string CifsShares(IReadOnlyList<StorageScanItemDto> shares, int limit) => Lines(shares, StorageScanItem, limit);

    private static IReadOnlyList<string> Cleaned(IEnumerable<string> items) =>
        [.. items.Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal)];
}
