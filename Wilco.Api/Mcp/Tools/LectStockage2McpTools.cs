using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: Ceph, PBS and storage": lists read on a node to add a storage, disabled storages,
///     configuration to modify, preview of the removal and of the purge. Reads only: each tool takes over the checks of an API action.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectStockage2McpTools(InfraMcpGate gate, IStorageEditService storages, IStoragePurgeService purges, ILogger<LectStockage2McpTools> logger)
    : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string StorageHelp = "Storage id, as in Proxmox.";

    [McpServerTool(Name = "scan_storage", Title = "Scan a node for a storage field", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What a node lists to fill a field of 'add a storage': LVM groups, thin pools, ZFS pools, CephFS, iSCSI targets, by kind (lvm, lvmthin, zfs, dir, iscsi, cephfs, rbd). Nothing is changed.")]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.ScanAsync))]
    public Task<string> ScanStorageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("lvm, lvmthin, zfs, dir, iscsi, cephfs or rbd.")] [Required] [MaxLength(16)] string kind,
        [Description("Node read. Omit for the first one online.")] [MaxLength(64)] string? node = null,
        [Description("Volume group (lvmthin).")] [MaxLength(128)] string? vg = null,
        [Description("Portal address (iscsi).")] [MaxLength(256)] string? portal = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Lines(await storages.ScanAsync(dc, kind, node, vg, portal, ct), InfraMcpRules.StorageScanItem, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_storage_disabled", Title = "Get the disabled storages", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Storages of a datacenter that are disabled (absent from the Proxmox list), one line each: type, content, shared, target. Nothing is changed.")]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.DisabledAsync))]
    public Task<string> GetStorageDisabledAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Lines(await storages.DisabledAsync(dc, ct), InfraMcpRules.StorageDisabledItem, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_storage_edit", Title = "Get a storage to edit", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Settings of one storage that 'Edit' shows: type, target, content and accepted content, nodes, enabled, retention, then the VMs and CTs with a disk or ISO on it.")]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.GetEditAsync))]
    public Task<string> GetStorageEditAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageHelp)] [Required] [MaxLength(64)] string storage,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.StorageEditForm(await storages.GetEditAsync(dc, storage, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_storage_removal", Title = "Get what removing a storage does", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Preview of 'Remove from Proxmox' for a storage: what stays visible no more (ISOs, backups, nodes) and the VMs that forbid the removal. Nothing is changed.")]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.GetRemovalAsync))]
    public Task<string> GetStorageRemovalAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageHelp)] [Required] [MaxLength(64)] string storage,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.StorageRemoval(await storages.GetRemovalAsync(dc, storage, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "preview_storage", Title = "Preview a storage purge", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Dry run of the prune rule of a storage: rule, backups counted, those the rule would remove, protected ones, VMs losing the most. Nothing is deleted.")]
    [McpMirror(typeof(StoragePurgeController), nameof(StoragePurgeController.PreviewAsync))]
    public Task<string> PreviewStorageAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageHelp)] [Required] [MaxLength(64)] string storage,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.StoragePurgePreview(await purges.PreviewAsync(dc, storage, ct), InfraMcpRules.Limit(limit)), ct);
}
