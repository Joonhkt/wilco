using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Reads: Ceph, PBS and storage": short text of the lists read to add, modify, remove or purge a storage. Written field by
///     field: a DTO added later does not come out unless this file says so; no secret goes through it.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>Backups of a PBS group; none: say it with the group name, never "No results" nor the bare PBS error.</summary>
    public static string PbsSnapshots(IReadOnlyList<PbsSnapshotDto> snapshots, string type, string backupId, int limit) =>
        snapshots.Count == 0 ? string.Format(C, Messages.Mcp_Lect_PbsNoSnapshots, $"{type}/{backupId}") : Describe(snapshots, limit);

    public static string StorageScanItem(StorageScanItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Words.Labeled(item.Value, LectFacts(item.Detail, LectFact(Messages.Mcp_LectS2_Warning, item.Warning)));
    }

    public static string StorageDisabledItem(StorageSummary item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Words.Labeled($"{item.Storage} ({item.Node})", LectFacts(LectFact(Messages.Mcp_LectS2_Type, item.Type), LectFact(Messages.Mcp_Lect_Content, item.Content),
            LectFact(Messages.Mcp_Lect_Shared, item.Shared ? Messages.Mcp_Lect_Yes : null), LectFact(Messages.Mcp_LectS2_Target, item.Target)));
    }

    public static string StorageEditForm(StorageEditFormDto form, int limit)
    {
        ArgumentNullException.ThrowIfNull(form);
        var head = Words.Labeled(form.Id, LectFacts(LectFact(Messages.Mcp_LectS2_Type, form.Type), LectFact(Messages.Mcp_Lect_Shared, LectYesNo(form.Shared)),
            LectFact(Messages.Mcp_LectS2_Target, form.Target), LectFact(Messages.Mcp_Lect_Content, LectList(form.Content)),
            LectFact(Messages.Mcp_LectS2_AllowedContent, LectList(form.AllowedContent)), LectFact(Messages.Mcp_Lect_Nodes, form.Nodes.Count == 0 ? Messages.Mcp_LectS2_AllNodes : LectList(form.Nodes)),
            LectFact(Messages.Mcp_Lect_Enabled, LectYesNo(form.Enabled)), LectFact(Messages.Mcp_LectS2_Retention, form.Retention)));
        return LectHeaded(head, form.Uses, StorageUse, limit);
    }

    public static string StorageRemoval(StorageRemovalDto removal, int limit)
    {
        ArgumentNullException.ThrowIfNull(removal);
        var head = Words.Labeled(removal.Id, LectFacts(LectFact(Messages.Mcp_LectS2_Type, removal.Type), LectFact(Messages.Mcp_LectS2_Target, removal.Target),
            LectFact(Messages.Mcp_Lect_Nodes, removal.NodeCount), LectFact(Messages.Mcp_LectS2_Isos, StorageCount(removal.IsoCount, removal.IsoBytes)),
            LectFact(Messages.Mcp_LectS2_Backups, StorageCount(removal.BackupCount, removal.BackupBytes)),
            LectFact(Messages.Mcp_LectS2_IsoSetting, removal.IsoSetting ? Messages.Mcp_Lect_Yes : null)));
        return LectHeaded(head, removal.Uses, StorageUse, limit);
    }

    public static string StoragePurgePreview(StoragePurgePreviewDto preview, int limit)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var head = Words.Labeled(preview.Storage, LectFacts(LectFact(Messages.Mcp_LectS2_Rule, preview.RuleText.Length > 0 ? preview.RuleText : preview.Rule),
            LectFact(Messages.Mcp_Lect_Nodes, LectList(preview.Nodes)), LectFact(Messages.Mcp_LectS2_Backups, StorageCount(preview.BackupCount, preview.BackupBytes)),
            LectFact(Messages.Mcp_LectS2_ToRemove, StorageCount(preview.RemoveCount, preview.RemoveBytes)), LectFact(Messages.Mcp_LectS2_Protected, preview.ProtectedCount),
            LectFact(Messages.Mcp_LectS2_Refusal, preview.Refusal)));
        return LectHeaded(head, preview.Vms, vm => Words.Labeled($"{Messages.Mcp_Lect_Vm} {vm.VmId}", LectFacts(vm.Name, LectFact(Messages.Mcp_LectS2_ToRemove, vm.RemoveCount))), limit);
    }

    private static string StorageUse(StorageUseDto use) =>
        Words.Labeled($"{Messages.Mcp_Lect_Vm} {use.VmId} {use.Name}", LectFacts(LectFact(Messages.Mcp_Lect_Node, use.Node),
            LectFact(Messages.Mcp_Lect_State, use.Running ? Messages.Mcp_LectS2_Running : Messages.Mcp_LectS2_Stopped),
            LectFact(Messages.Mcp_LectS2_Disks, LectList(use.Disks)), LectFact(Messages.Mcp_LectS2_Drives, use.Drives.Count > 0 ? LectList(use.Drives) : null)));

    private static string? StorageCount(int count, long bytes) => count > 0 ? $"{count} ({DisplayFormat.Bytes(bytes)})" : null;
}
