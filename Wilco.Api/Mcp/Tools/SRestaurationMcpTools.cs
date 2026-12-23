using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: PBS restores and backup files": browse and search a PBS backup of a VM,
///     missing token rights, restore a file into the VM, restore an archive or a PBS backup to a new VM, test the
///     restore of a group, note, protection and deletion of a non-PBS backup. Each tool takes over the checks of its action
///     (<see cref="McpMirrorAttribute" />), the arming of the datacenter as on screen, and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SRestaurationMcpTools(
    InfraMcpGate gate,
    IBackupFilesService files,
    IPbsRestoreService restore,
    IPbsRestoreTestService tests,
    IGuestOperationsService guests,
    IInventoryService inventory,
    IGuestLockWaiter locks,
    ILogger<SRestaurationMcpTools> logger) : EcrVmMcpBase(gate, locks, logger)
{
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string VolumeHelp = "PBS backup volume id (see list_guest_backups).";
    private const string PathHelp = "Folder path in the backup, as listed by list_backup_file (empty: the disks).";

    // ------------------------------------------------------------------ files of a PBS backup (read)

    [McpServerTool(Name = "list_backup_file", Title = "List the files of a backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Content of a folder of a PBS backup of a VM (the root: its disks), like Backups > Browse files. Nothing is written.")]
    [McpMirror(typeof(BackupFilesController), nameof(BackupFilesController.ListAsync))]
    public Task<string> ListBackupFileAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(VolumeHelp)] [Required] [MaxLength(512)] string volume,
        [Description(PathHelp)] [MaxLength(1024)] string? path = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(datacenter, vmId, async dc =>
            InfraMcpRules.BackupFilesLines((await files.ListAsync(dc, vmId, volume.Trim(), path, ct)).Entries, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_file_search", Title = "Search the files of a backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Search by name in a folder of a PBS backup of a VM and its subfolders (capped). Nothing is written.")]
    [McpMirror(typeof(BackupFilesController), nameof(BackupFilesController.SearchAsync))]
    public Task<string> GetBackupFileSearchAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(VolumeHelp)] [Required] [MaxLength(512)] string volume,
        [Description("Part of the name to find.")] [Required] [MaxLength(255)] string query,
        [Description(PathHelp)] [MaxLength(1024)] string? path = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(datacenter, vmId, async dc =>
            InfraMcpRules.BackupFilesSearch(await files.SearchAsync(dc, vmId, volume.Trim(), path, query, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_backup_file_access", Title = "Check the token can browse backups", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Rights the datacenter token lacks to browse or restore the PBS backups of a VM (on the VM and the given storages); none: nothing lacks.")]
    [McpMirror(typeof(BackupFilesController), nameof(BackupFilesController.AccessAsync))]
    public Task<string> GetBackupFileAccessAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Storages to check too (where files would be restored).")] [MaxLength(20)] string[]? storages = null, CancellationToken ct = default) =>
        ReadAsync(datacenter, vmId, async dc => await files.TokenRefusalAsync(dc, vmId, storages ?? [], ct) ?? Messages.Mcp_SRestauration_AccessOk, ct);

    // ------------------------------------------------------------------ writes on a VM

    [McpServerTool(Name = "restore_backup_file", Title = "Restore a file into a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Put a file (60 KB max) of a PBS backup back into the VM by its agent: Beside (copy) or Replace (old kept; VM name typed as " +
                 "confirmName)." + Arming)]
    [McpMirror(typeof(BackupFilesController), nameof(BackupFilesController.RestoreAsync))]
    public Task<string> RestoreBackupFileAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(VolumeHelp)] [Required] [MaxLength(512)] string volume,
        [Description("File path in the backup (see list_backup_file).")] [Required] [MaxLength(1024)] string path,
        [Description("Folder of the VM to put it in (C:\\inetpub\\wwwroot\\, /etc/nginx).")] [Required] [MaxLength(1024)] string targetDirectory,
        [Description("Beside or Replace.")] [AllowedValues(nameof(BackupFileRestoreMode.Beside), nameof(BackupFileRestoreMode.Replace))] string mode = nameof(BackupFileRestoreMode.Beside),
        [Description("Replace only: " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default)
    {
        var kind = Enum.Parse<BackupFileRestoreMode>(mode);
        return OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, TokenArmingRules.FileRestore, vmId)], async guest =>
                InfraMcpRules.BackupFileRestored(Format(Messages.Mcp_SRestauration_File, guest, path.Trim()), await files.RestoreAsync(guest.Datacenter.Id, vmId,
                    new BackupFileRestoreRequest { Volume = volume.Trim(), Path = path.Trim(), TargetDirectory = targetDirectory.Trim(), Mode = kind }, Gate.User, ct)),
            ct, before: guest => kind == BackupFileRestoreMode.Replace ? Confirm(guest, confirmName) : Task.CompletedTask);
    }

    [McpServerTool(Name = "update_guest_backup_volumes", Title = "Edit the note or protection of a backup", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the note or the protection of a backup of a VM that is not on a PBS (NAS, folder); omitted values are kept." + Arming)]
    [McpMirror(typeof(GuestBackupVolumesController), nameof(GuestBackupVolumesController.UpdateAsync))]
    public Task<string> UpdateGuestBackupVolumesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup volume id (see list_guest_backups).")] [Required] [MaxLength(512)] string volId,
        [Description("New note (empty: none).")] [MaxLength(2000)] string? notes = null,
        [Description("Protected (never pruned nor deleted).")] bool? isProtected = null, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, TokenArmingRules.BackupVolumeEdit, vmId)], async guest =>
        {
            // The window opens with the current note and protection: what is not given stays as is.
            var current = (await guests.GetBackupsAsync(guest.Datacenter.Id, vmId, ct)).Backups.FirstOrDefault(b => b.VolId == volId.Trim());
            return InfraMcpRules.Operation(Format(Messages.Mcp_SRestauration_Volume, guest, volId.Trim()), await guests.UpdateBackupVolumeAsync(guest.Datacenter.Id, vmId,
                new BackupVolumeRequest { VolId = volId.Trim(), Notes = notes ?? current?.Notes ?? "", Protected = isProtected ?? current?.Protected ?? false }, Gate.User, ct));
        }, ct);

    [McpServerTool(Name = "delete_guest_backup_volumes", Title = "Delete a backup of a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a backup of a VM that is not on a PBS (NAS, folder); refused when protected. Cannot be undone: ask the user to type the VM name " +
                 "and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestBackupVolumesController), nameof(GuestBackupVolumesController.DeleteAsync))]
    public Task<string> DeleteGuestBackupVolumesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup volume id (see list_guest_backups).")] [Required] [MaxLength(512)] string volId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, TokenArmingRules.BackupVolumeDelete, vmId)], async guest =>
                InfraMcpRules.Operation(Format(Messages.Mcp_SRestauration_VolumeDelete, guest, volId.Trim()),
                    await guests.DeleteBackupVolumeAsync(guest.Datacenter.Id, vmId, volId.Trim(), confirmName.Trim(), Gate.User, ct)),
            ct, before: guest => Confirm(guest, confirmName));

    // ------------------------------------------------------------------ restores to a new VM

    [McpServerTool(Name = "restore_backup_restore", Title = "Restore an archive to a new VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Restore a backup archive of a file storage (NAS, folder: vzdump) to a new VM: free VMID, online node, name and disk storage chosen; " +
                 "the original is not touched." + Arming)]
    [McpMirror(typeof(BackupRestoreController), nameof(BackupRestoreController.RestoreAsync))]
    public Task<string> RestoreBackupRestoreAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("File storage holding the archive.")] [Required] [MaxLength(64)] string storage,
        [Description("Archive volume id (nas:backup/vzdump-qemu-104-...).")] [Required] [MaxLength(512)] string volId,
        [Description("vm or ct.")] [Required] [AllowedValues("vm", "ct")] string backupType,
        [Description("VMID the archive was made from.")] [Required] [MaxLength(16)] string backupId,
        [Description("Node to restore on.")] [Required] [MaxLength(64)] string node,
        [Description("Free VMID for the new VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int newVmId,
        [Description("Name of the new VM.")] [Required] [MaxLength(63)] string name,
        [Description("Storage for all the disks (empty: the original ones).")] [MaxLength(64)] string? targetStorage = null,
        [Description("Start it once restored.")] bool startAfter = false,
        [Description("Keep its network cards unplugged (default true: no IP clash with the original).")] bool linkDown = true,
        [Description("New MAC addresses.")] bool regenerateMac = false, CancellationToken ct = default) =>
        NewVmAsync(datacenter, name, (dc, request) => restore.RestoreFileAsync(dc, request with { VolId = volId.Trim() }, Gate.User, ct),
            Request(storage, backupType, backupId, node, newVmId, name, targetStorage, startAfter, linkDown, regenerateMac), ct);

    [McpServerTool(Name = "restore_pbs_restore", Title = "Restore a PBS backup to a new VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Restore a PBS backup to a new VM (its own name). Clear backup on a keyed storage: refused unless keyless. Half-restored VM deleted." + Arming)]
    [McpMirror(typeof(PbsRestoreController), nameof(PbsRestoreController.RestoreAsync))]
    public Task<string> RestorePbsRestoreAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("PBS server id (see list_pbs).")] [Required] [MaxLength(64)] string serverId,
        [Description("Datastore.")] [Required] [MaxLength(64)] string store,
        [Description("PBS storage of the datacenter that writes in this datastore.")] [Required] [MaxLength(64)] string storage,
        [Description("vm or ct.")] [Required] [AllowedValues("vm", "ct")] string backupType,
        [Description("Group id (VMID).")] [Required] [MaxLength(16)] string backupId,
        [Description("Backup time: ISO 8601 date or Unix seconds.")] [Required] [MaxLength(40)] string time,
        [Description("Node to restore on.")] [Required] [MaxLength(64)] string node,
        [Description("Free VMID for the new VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int newVmId,
        [Description("Name of the new VM.")] [Required] [MaxLength(63)] string name,
        [Description("Namespace (empty: root).")] [MaxLength(128)] string? ns = null,
        [Description("Storage for all the disks (empty: the original ones).")] [MaxLength(64)] string? targetStorage = null,
        [Description("Start it once restored.")] bool startAfter = false,
        [Description("Keep its network cards unplugged (default true).")] bool linkDown = true,
        [Description("New MAC addresses.")] bool regenerateMac = false,
        [Description("Start it while its disks are copied (VM only).")] bool liveRestore = false,
        [Description("Restore rate limit in MiB/s (empty: none).")] [Range(1, 100_000)] int? bwlimitMbps = null,
        [Description("Unencrypted backup on a PBS storage with a key: restore through a temporary PBS storage without key (see get options KeyRefused).")]
        bool keyless = false, CancellationToken ct = default)
    {
        var at = InfraMcpRules.PbsTime(time);
        return NewVmAsync(datacenter, name, (dc, request) => restore.RestoreAsync(dc, serverId.Trim(), store.Trim(), TextRules.NullIfBlank(ns),
                request with { Time = at!.Value, LiveRestore = liveRestore, BwlimitMbps = bwlimitMbps, Keyless = keyless }, Gate.User, ct),
            Request(storage, backupType, backupId, node, newVmId, name, targetStorage, startAfter, linkDown, regenerateMac), ct,
            at is null ? string.Format(C, Messages.Mcp_SPbs_BadTime, time) : null);
    }

    [McpServerTool(Name = "test_pbs_restore", Title = "Test the restore of a PBS backup group", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Restore the last backup of a group into a temporary VM, start and check it, then delete it even on failure. A job: wait_job." + Arming)]
    [McpMirror(typeof(PbsRestoreController), nameof(PbsRestoreController.TestAsync))]
    public Task<string> TestPbsRestoreAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("PBS server id (see list_pbs).")] [Required] [MaxLength(64)] string serverId,
        [Description("Datastore.")] [Required] [MaxLength(64)] string store,
        [Description("vm or ct.")] [Required] [AllowedValues("vm", "ct")] string backupType,
        [Description("Group id (VMID).")] [Required] [MaxLength(16)] string backupId,
        [Description("Namespace (empty: root).")] [MaxLength(128)] string? ns = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = Tool();
            var dc = await Gate.DatacenterAsync(datacenter, ct, tool);
            await Gate.CheckAsync(Mirror(), new McpTarget(dc.Id), tool, true, ct);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var group = $"{backupType}/{backupId.Trim()}";
            return await Gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.RestoreTest, null, TokenArmingRules.ObjectName($"{store.Trim()} {group}"))],
                async () => InfraMcpRules.Operation(string.Format(C, Messages.Mcp_SRestauration_Test, group), await tests.StartAsync(dc.Id, serverId.Trim(), store.Trim(),
                    TextRules.NullIfBlank(ns), new PbsRestoreTestRequest { BackupType = backupType, BackupId = backupId.Trim() }, Gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ commun

    private static PbsRestoreRequest Request(string storage, string backupType, string backupId, string node, int newVmId, string name, string? targetStorage,
        bool startAfter, bool linkDown, bool regenerateMac) => new()
    {
        Storage = storage.Trim(), BackupType = backupType, BackupId = backupId.Trim(), Node = node.Trim(), NewVmId = newVmId, Name = name.Trim(),
        TargetStorage = targetStorage?.Trim() ?? "", StartAfter = startAfter, LinkDown = linkDown, RegenerateMac = regenerateMac
    };

    /// <summary>
    ///     Restore to a new VM: checks of the action (VM creation on the whole datacenter, refusals audited), refusal known
    ///     in advance, then the arming of the datacenter with the name of the VM to create, like <c>create_vm</c>, and the screen's service.
    /// </summary>
    private Task<string> NewVmAsync(string datacenter, string name, Func<string, PbsRestoreRequest, Task<OperationResult>> act, PbsRestoreRequest request,
        CancellationToken ct, string? refusal = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await Gate.DatacenterAsync(datacenter, ct, tool);
            await Gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id), tool, true, ct);
            if (refusal is not null)
                throw ApiException.Validation(refusal);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await Gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.RestoreToNewVm, null, name.Trim())], async () =>
                InfraMcpRules.Operation(string.Format(C, Messages.Mcp_SRestauration_New, request.BackupType + "/" + request.BackupId, request.Name),
                    await act(dc.Id, request)), ct);
        });

    /// <summary>Read: checks of the mirrored action on the VM (roles, function, scope, refusals audited), then the service.</summary>
    private Task<string> ReadAsync(string datacenter, int vmId, Func<string, Task<string>> read, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var tool = McpMirrors.ToolName(GetType(), method);
            var dc = await Gate.DatacenterAsync(datacenter, ct);
            await Gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id, vmId), tool, false, ct);
            return await read(dc.Id);
        });

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
