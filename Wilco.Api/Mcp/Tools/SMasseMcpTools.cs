using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: bulk actions and Tools": the inventory's bulk bar (power, HA, snapshots, protection,
///     agent, migration, backup, RAM), bulk CPU, RAM taken back, applied tools, re-read updates. Each tool takes over the checks of
///     its action (<see cref="McpMirrorAttribute" />); VMs outside the scope are set aside as in the API (counted in the preview, never
///     named, refusals audited at launch). A bulk action first shows the preview and its previewId; it only acts with that previewId,
///     recomputed here (otherwise the new preview), then under the arming of each of its VMs, as on screen.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SMasseMcpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    IGuestDeleteService deletes,
    IInfraScope scope,
    IInventoryService inventory,
    ICpuBulkService cpuBulk,
    IRamReclaimService ramReclaim,
    IToolsService tools,
    ILogger<SMasseMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string VmIds = "VMIDs of the VMs or containers of this datacenter, at most 100.";
    private const string Preview = "previewId of the preview just shown, once the user agreed. Omit to get the preview.";
    private const string Typed = "Text typed by the user to confirm, as the preview says (never filled in by you).";
    private const string Limit = "Max lines (default 100, at most 500).";
    private const string Flow = " Without previewId: the preview only; with it: acts.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ bulk bar: reads (plans)

    [McpServerTool(Name = "get_guests_delete_plan", Title = "Plan the deletion of several VMs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What deleting these VMs would do, like the Delete window: each VM, what blocks it (running, busy), its PBS backups. Read only: nothing is deleted.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetDeletePlanAsync))]
    public Task<string> GetGuestsDeletePlanAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmCreate], ct);
            return InfraMcpRules.Describe(await deletes.PlanAsync(batch.Targets, ct), InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "get_guests_protected", Title = "Which VMs are protected", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Among these VMs, those whose Proxmox protection is set (bulk bar: 'Remove the protection' is greyed when none is). Read only.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetProtectedAsync))]
    public Task<string> GetGuestsProtectedAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmConfig], ct);
            var protectedOnes = await guests.GetProtectedAsync(batch.Targets, ct);
            return InfraMcpRules.Lines([.. batch.Guests.Where(g => protectedOnes.Any(p => p.VmId == g.Guest.VmId))], g => g.DisplayName, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "get_guests_bulk_migration_plan", Title = "Plan a bulk migration", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Plan of a migration of several VMs, like the migration window: target nodes, RAM after arrival, Proxmox verdict per VM, advised target. Read only.")]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.GetBulkMigrationPlanAsync))]
    public Task<string> GetGuestsBulkMigrationPlanAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Limit)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmMigrate], ct, lot: true);
            return InfraMcpRules.Describe(await guests.GetBulkMigrationPlanAsync(batch.Targets, ct), InfraMcpRules.Limit(limit));
        });

    // ------------------------------------------------------------------ bulk bar: power, HA

    [McpServerTool(Name = "bulk_guests_power", Title = "Power several VMs", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Same power action on several VMs of a datacenter; result VM by VM." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkPowerAsync))]
    public Task<string> BulkGuestsPowerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Power action.")] [AllowedValues("Start", "Shutdown", "Stop", "Reboot", "Reset", "Suspend", "Resume")] string action,
        [Description("Shutdown: force the stop after the timeout.")] bool forceStop = false,
        [Description("Shutdown: seconds before forcing (optional).")] [Range(1, 3600)] int? timeoutSeconds = null,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        PowerAsync(datacenter, vmIds, action, forceStop, timeoutSeconds, previewId, async (request, what) =>
            InfraMcpRules.MassResult(what, await guests.BulkPowerAsync(request, gate.User, ct), InfraMcpRules.DefaultLimit), ct);

    [McpServerTool(Name = "bulk_guests_power_job", Title = "Power several VMs in one job", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Same power action on several VMs of a datacenter, one job (see wait_job)." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkPowerJobAsync))]
    public Task<string> BulkGuestsPowerJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Power action.")] [AllowedValues("Start", "Shutdown", "Stop", "Reboot", "Reset", "Suspend", "Resume")] string action,
        [Description("Shutdown: force the stop after the timeout.")] bool forceStop = false,
        [Description("Shutdown: seconds before forcing (optional).")] [Range(1, 3600)] int? timeoutSeconds = null,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        PowerAsync(datacenter, vmIds, action, forceStop, timeoutSeconds, previewId, async (request, what) =>
            JobText(what, await guests.BulkPowerJobAsync(request, gate.User, ct)), ct);

    [McpServerTool(Name = "bulk_guests_ha", Title = "Change the HA of several VMs", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("HA of several VMs (Add, Ignored, Disabled, Remove); result VM by VM." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkHaAsync))]
    public Task<string> BulkGuestsHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("HA action.")] [AllowedValues("Add", "Ignored", "Disabled", "Remove")] string action,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        HaAsync(datacenter, vmIds, action, previewId, async (request, what) =>
            InfraMcpRules.MassResult(what, await guests.BulkHaAsync(request, gate.User, ct), InfraMcpRules.DefaultLimit), ct);

    [McpServerTool(Name = "bulk_guests_ha_job", Title = "Change the HA of several VMs in one job", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("HA of several VMs (Add, Ignored, Disabled, Remove), one job." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkHaJobAsync))]
    public Task<string> BulkGuestsHaJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("HA action.")] [AllowedValues("Add", "Ignored", "Disabled", "Remove")] string action,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        HaAsync(datacenter, vmIds, action, previewId, async (request, what) => JobText(what, await guests.BulkHaJobAsync(request, gate.User, ct)), ct);

    // ------------------------------------------------------------------ bulk bar: latest snapshot of each one

    [McpServerTool(Name = "bulk_guests_snapshot_rollback_job", Title = "Roll back several VMs to their last snapshot", Destructive = true, Idempotent = false,
        OpenWorld = false)]
    [Description("Roll each VM back to its last snapshot, one job; the preview gives the text to type." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkSnapshotRollbackJobAsync))]
    public Task<string> BulkGuestsSnapshotRollbackJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(Typed)] [MaxLength(200)] string? confirmName = null, CancellationToken ct = default) =>
        SnapshotLastAsync(datacenter, vmIds, SnapshotLastAction.Rollback, [Capabilities.VmSnapshots], [TokenArmingRules.Rollback], previewId, confirmName, ct);

    [McpServerTool(Name = "bulk_guests_snapshot_rollback_delete_job", Title = "Roll back to the last snapshot and delete it", Destructive = true,
        Idempotent = false, OpenWorld = false)]
    [Description("Roll each VM back to its last snapshot, then delete it; one job, text to type." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkSnapshotRollbackDeleteJobAsync))]
    public Task<string> BulkGuestsSnapshotRollbackDeleteJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(Typed)] [MaxLength(200)] string? confirmName = null, CancellationToken ct = default) =>
        SnapshotLastAsync(datacenter, vmIds, SnapshotLastAction.RollbackDelete, [Capabilities.VmSnapshots, Capabilities.VmSnapshotsDelete],
            [TokenArmingRules.Rollback, TokenArmingRules.SnapshotDelete], previewId, confirmName, ct);

    [McpServerTool(Name = "bulk_guests_snapshot_delete_job", Title = "Delete the last snapshot of several VMs", Destructive = true, Idempotent = false,
        OpenWorld = false)]
    [Description("Delete the last snapshot of each VM, one job; the preview gives the text to type." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkSnapshotDeleteJobAsync))]
    public Task<string> BulkGuestsSnapshotDeleteJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description(Typed)] [MaxLength(200)] string? confirmName = null, CancellationToken ct = default) =>
        SnapshotLastAsync(datacenter, vmIds, SnapshotLastAction.Delete, [Capabilities.VmSnapshotsDelete], [TokenArmingRules.SnapshotDelete], previewId,
            confirmName, ct);

    // ------------------------------------------------------------------ bulk bar: protection, agent, migration, backup, RAM

    [McpServerTool(Name = "bulk_guests_protection_job", Title = "Protect or unprotect several VMs", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set or remove the Proxmox protection of several VMs, one job." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkProtectionJobAsync))]
    public Task<string> BulkGuestsProtectionJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("True: protect; false: remove the protection.")] bool protect,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmConfig], ct);
            return await MassAsync(batch, Label(TokenArmingRules.Protection), Status(batch), [], previewId, protect ? "1" : "0", false, null,
                VmGestures(batch, TokenArmingRules.Protection), () => JobOfAsync(Label(TokenArmingRules.Protection),
                    guests.BulkProtectionJobAsync(new BulkProtectionRequest { Targets = batch.Targets, Protected = protect }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "bulk_guests_agent_job", Title = "Turn on the QEMU agent of several VMs", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Turn on the QEMU agent option of several VMs, one job; counts at the next start." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkAgentJobAsync))]
    public Task<string> BulkGuestsAgentJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmConfig], ct);
            return await MassAsync(batch, Label(TokenArmingRules.GuestAgent), Status(batch), [], previewId, null, false, null,
                VmGestures(batch, TokenArmingRules.GuestAgent), () => JobOfAsync(Label(TokenArmingRules.GuestAgent),
                    guests.BulkAgentJobAsync(new BulkAgentRequest { Targets = batch.Targets }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "bulk_guests_migrate", Title = "Migrate several VMs", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Migrate several VMs to one node, one job (see get_guests_bulk_migration_plan)." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkMigrateAsync))]
    public Task<string> BulkGuestsMigrateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Target node.")] [Required] [MaxLength(64)] string targetNode,
        [Description("Live migration of running VMs (default true).")] bool online = true,
        [Description("Target storage for local disks (optional).")] [MaxLength(64)] string? targetStorage = null,
        [Description("Go over the RAM reserve of the target, as the user chose on screen (default false).")] bool overrideReserve = false,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmMigrate], ct, lot: true);
            var target = targetNode.Trim();
            var storage = string.IsNullOrWhiteSpace(targetStorage) ? null : targetStorage.Trim();
            var items = batch.Guests.Select(g => new McpMassItem(g.Guest.Name, g.Guest.VmId, $"{g.Guest.Node} → {target}")).ToList();
            var gestures = batch.Guests.Select(g => new McpGesture(g.Datacenter, TokenArmingRules.Migrate, g.Guest.VmId, TargetNode: target)).ToList();
            return await MassAsync(batch, Label(TokenArmingRules.Migrate), items, [], previewId, $"{target}|{storage}|{overrideReserve}", online, null, gestures,
                () => JobOfAsync(Label(TokenArmingRules.Migrate), guests.BulkMigrateAsync(new BulkMigrateRequest
                {
                    Targets = batch.Targets, TargetNode = target, Online = online, TargetStorage = storage, OverrideReserve = overrideReserve
                }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "bulk_guests_backup", Title = "Back up several VMs now", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Back up several VMs now to one storage; 'stop' mode stops them." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkBackupAsync))]
    public Task<string> BulkGuestsBackupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Backup storage.")] [Required] [MaxLength(64)] string storage,
        [Description("'snapshot' (no downtime), 'suspend' or 'stop'. Omit for the default.")] [AllowedValues("snapshot", "suspend", "stop")] string? mode = null,
        [Description("Note kept with each backup.")] [MaxLength(200)] string? notes = null,
        [Description("Protect the backups from pruning.")] bool protect = false,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmBackups], ct);
            var what = Label(TokenArmingRules.Backup);
            var request = new BulkBackupRequest
            {
                Targets = batch.Targets,
                Backup = new BackupRequest { Storage = storage.Trim(), Mode = mode is null ? null : Enum.Parse<BackupMode>(mode, true), Notes = notes, Protected = protect }
            };
            // Like backup_guest: the snapshot and suspend modes are exempt from arming on screen; "stop" (or the default mode) requests it first.
            return await MassAsync(batch, what, Status(batch), [], previewId, $"{storage.Trim()}|{mode}|{protect}", false, null,
                VmGestures(batch, TokenArmingRules.Backup), async () => InfraMcpRules.MassResult(what, await guests.BulkBackupAsync(request, gate.User, ct),
                    InfraMcpRules.DefaultLimit), ct, armFirst: mode is not ("snapshot" or "suspend"));
        });

    [McpServerTool(Name = "bulk_guests_ram_reduction", Title = "Reduce the RAM of several VMs", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Reduce the RAM of several VMs (Health); never under the used RAM." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkRamReductionAsync))]
    public Task<string> BulkGuestsRamReductionAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("New RAM per VM, 'VMID=MB' (e.g. 101=2048), at most 100.")] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] string[] memory,
        [Description("Restart the VMs so the RAM counts at once (needs the power right too).")] bool restartNow = false,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var (wanted, error) = InfraMcpRules.MemoryItems(memory);
            if (wanted is null)
            {
                // The datacenter first: outside the scope, the refusal is traced like any action; otherwise the badly written RAM is reported.
                await gate.DatacenterAsync(datacenter, ct, McpMirrors.ToolName(GetType(), nameof(BulkGuestsRamReductionAsync)));
                throw new McpException(error!);
            }
            var batch = await BatchAsync(datacenter, [.. wanted.Select(w => w.VmId)], restartNow ? [Capabilities.VmConfig, Capabilities.VmPower] : [Capabilities.VmConfig], ct);
            var what = Label(TokenArmingRules.Config);
            var kept = wanted.Where(w => batch.Guests.Any(g => g.Guest.VmId == w.VmId)).ToList();
            var items = batch.Guests.Select(g => new McpMassItem(g.Guest.Name, g.Guest.VmId,
                string.Format(C, Messages.Mcp_SMasse_Memory, g.Guest.MemTotal / (1024 * 1024), kept.First(w => w.VmId == g.Guest.VmId).MemoryMb))).ToList();
            var gestures = VmGestures(batch, TokenArmingRules.Config).Concat(restartNow ? VmGestures(batch, TokenArmingRules.Reboot) : []).ToList();
            return await MassAsync(batch, what, items, [], previewId, null, restartNow, null, gestures, async () =>
                InfraMcpRules.MassResult(what, await guests.BulkReduceMemoryAsync(new BulkMemoryRequest
                {
                    Items = [.. kept.Select(k => new GuestMemoryTarget
                    {
                        DatacenterId = batch.Dc.Id, VmId = k.VmId, Name = batch.Guests.First(g => g.Guest.VmId == k.VmId).Guest.Name, MemoryMb = k.MemoryMb
                    })],
                    RestartNow = restartNow
                }, gate.User, ct), InfraMcpRules.DefaultLimit), ct);
        });

    // ------------------------------------------------------------------ Outils

    [McpServerTool(Name = "preview_cpu_bulk", Title = "Preview a CPU change on several VMs", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What changing the CPU of several VMs would do (Tools > VMs in bulk > Change the CPU), VM by VM, and the previewId for apply_cpu_bulk. " +
                 "Nothing is changed.")]
    [McpMirror(typeof(CpuBulkController), nameof(CpuBulkController.PreviewAsync))]
    public Task<string> PreviewCpuBulkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("CPU type (e.g. host, x86-64-v2-AES).")] [MaxLength(64)] string? cpuType = null,
        [Description("Sockets.")] [Range(1, 4)] int? sockets = null,
        [Description("Cores per socket.")] [Range(1, 512)] int? cores = null,
        [Description("CPU limit (0 = none).")] [Range(0, 512)] double? cpuLimit = null,
        [Description("CPU weight.")] [Range(1, 262144)] int? cpuUnits = null,
        [Description("HotIfPossible (default) or RestartNow.")] [AllowedValues("HotIfPossible", "RestartNow")] string mode = "HotIfPossible",
        [Description("Only reboot VMs whose change waits for a restart.")] bool rebootOnly = false, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await ToolsDatacenterAsync(datacenter, ct);
            var request = CpuRequest(vmIds, cpuType, sockets, cores, cpuLimit, cpuUnits, mode, rebootOnly);
            var (items, choice) = CpuItems(await cpuBulk.PreviewAsync(dc.Id, request, ct), request);
            return InfraMcpRules.MassPreview(Label(TokenArmingRules.CpuBulk), dc.Name, items, [], 0,
                InfraMcpRules.MassPreviewId("apply_cpu_bulk", dc.Id, items, choice), null, InfraMcpRules.DefaultLimit, "apply_cpu_bulk");
        });

    [McpServerTool(Name = "apply_cpu_bulk", Title = "Change the CPU of several VMs", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change the CPU of several VMs, one job (arguments as preview_cpu_bulk)." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(CpuBulkController), nameof(CpuBulkController.ApplyAsync))]
    public Task<string> ApplyCpuBulkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("CPU type (e.g. host, x86-64-v2-AES).")] [MaxLength(64)] string? cpuType = null,
        [Description("Sockets.")] [Range(1, 4)] int? sockets = null,
        [Description("Cores per socket.")] [Range(1, 512)] int? cores = null,
        [Description("CPU limit (0 = none).")] [Range(0, 512)] double? cpuLimit = null,
        [Description("CPU weight.")] [Range(1, 262144)] int? cpuUnits = null,
        [Description("HotIfPossible (default) or RestartNow.")] [AllowedValues("HotIfPossible", "RestartNow")] string mode = "HotIfPossible",
        [Description("Only reboot VMs whose change waits for a restart.")] bool rebootOnly = false,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await ToolsDatacenterAsync(datacenter, ct);
            var request = CpuRequest(vmIds, cpuType, sockets, cores, cpuLimit, cpuUnits, mode, rebootOnly);
            var (items, choice) = CpuItems(await cpuBulk.PreviewAsync(dc.Id, request, ct), request);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await ToolMassAsync(dc, Label(TokenArmingRules.CpuBulk), items, [], previewId, choice, false,
                [.. items.Select(i => new McpGesture(record, TokenArmingRules.CpuBulk, i.VmId))],
                () => JobOfAsync(Label(TokenArmingRules.CpuBulk), cpuBulk.ApplyAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "apply_ram_reclaim", Title = "Free the RAM of several VMs", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Free the host RAM of several VMs (cache, balloon), one job." + Flow + InfraMcpGestures.Arming)]
    [McpMirror(typeof(RamReclaimController), nameof(RamReclaimController.ApplyAsync))]
    public Task<string> ApplyRamReclaimAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(VmIds)] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await ToolsDatacenterAsync(datacenter, ct);
            var wanted = vmIds.Distinct().ToList();
            var analysis = await ramReclaim.AnalyseAsync(dc.Id, null, true, ct);
            var found = analysis.Guests.Where(g => wanted.Contains(g.VmId)).ToList();
            var items = found.Where(g => g.Skip is null)
                .Select(g => new McpMassItem(g.Name, g.VmId, string.Format(C, Messages.Mcp_SMasse_Memory, g.MemoryMb, g.TargetMb))).ToList();
            var aside = found.Where(g => g.Skip is not null).Select(g => $"{g.Name} ({g.VmId}) : {g.Skip}").ToList();
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            return await ToolMassAsync(dc, Label(TokenArmingRules.RamReclaim), items, aside, previewId, null, false,
                [.. items.Select(i => new McpGesture(record, TokenArmingRules.RamReclaim, i.VmId))],
                () => JobOfAsync(Label(TokenArmingRules.RamReclaim),
                    ramReclaim.ApplyAsync(dc.Id, new RamReclaimRequest { VmIds = [.. items.Select(i => i.VmId)], DatacenterId = dc.Id }, gate.User, ct)), ct,
                refused: wanted.Count - found.Count);
        });

    [McpServerTool(Name = "apply_tool", Title = "Apply a tool to a datacenter", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Apply a tool to the VMs of its preview (preview_tool), one job; vmIds picks." + Flow + InfraMcpGestures.Arming)]
    // Launch through MCP: "Tools" on the whole datacenter, as before (only the preview opens to the limited account, on its VMs).
    [McpMirror(typeof(ToolsController), nameof(ToolsController.ApplyAsync), WholeDatacenter = true)]
    public Task<string> ApplyToolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Tool.")] [Required] [AllowedValues("onboot", "ha", "ostype", "disk-move", "evacuate", "return", "cloudinit", "qemu-refresh")] string tool,
        [Description("Choice of the tool (source storage, node to empty...), as in preview_tool.")] [MaxLength(128)] string? choice = null,
        [Description("Option of the tool (evacuate: include stopped VMs; qemu-refresh: every VM on Ceph).")] bool option = false,
        [Description("Evacuate: put the node into HA maintenance first.")] bool haMaintenance = false,
        [Description("VMs to apply it to, among the applicable ones of the preview. Omit for the preselected ones.")] [MaxLength(TokenArmingRules.MaxObjects)]
        int[]? vmIds = null,
        [Description("VMs handled at the same time (default 1).")] [Range(1, 10)] int parallelism = 1,
        [Description(Preview)] [MaxLength(McpPreviewRules.Length)] string? previewId = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await ToolsDatacenterAsync(datacenter, ct, tool);
            var picked = string.IsNullOrWhiteSpace(choice) ? null : choice.Trim();
            var preview = await tools.PreviewAsync(dc.Id, tool, picked, option, haMaintenance, ct);
            var chosen = preview.Items.Where(i => i.Applicable && (vmIds is null ? i.Preselected : vmIds.Contains(i.VmId))).ToList();
            var aside = preview.Items.Where(i => !i.Applicable && vmIds?.Contains(i.VmId) == true).Select(i => $"{i.Name} ({i.VmId}) : {i.Reason}").ToList();
            var items = chosen.Select(i => new McpMassItem(i.Name, i.VmId, $"{i.Current} → {i.Proposed}")).ToList();
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var what = Label(TokenArmingRules.ToolApply) + " " + tool;
            return await ToolMassAsync(dc, what, items, aside, previewId, $"{tool}|{picked}|{haMaintenance}|{parallelism}", option,
                [.. items.Select(i => new McpGesture(record, TokenArmingRules.ToolApply, i.VmId, Name: tool))],
                () => JobOfAsync(what, tools.ApplyAsync(dc.Id, tool, new ToolApplyRequest
                {
                    Items = [.. chosen.Select(i => new ToolTarget { VmId = i.VmId, Argument = i.Argument, Name = i.Name })], Choice = picked, Option = option,
                    HaMaintenance = haMaintenance, Parallelism = parallelism
                }, gate.User, ct)), ct, refused: vmIds?.Distinct().Count(id => preview.Items.All(i => i.VmId != id)) ?? 0);
        });

    [McpServerTool(Name = "refresh_tool_updates", Title = "Read the updates of a node again", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Run 'apt update' on one node now and read its updates again; returns the task." + InfraMcpGestures.Arming)]
    [McpMirror(typeof(ToolsController), nameof(ToolsController.RefreshUpdatesAsync))]
    public Task<string> RefreshToolUpdatesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Node name.")] [Required] [MaxLength(64)] string node, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var name = node.Trim();
            var dc = await ToolsDatacenterAsync(datacenter, ct, node: name);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var what = Label(TokenArmingRules.UpdatesRefresh) + " " + name;
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.UpdatesRefresh, null, TokenArmingRules.ObjectName(name))],
                () => RefusedAsAuditedAsync(async () => InfraMcpRules.Operation(what, await tools.RefreshUpdatesAsync(dc.Id, name, gate.User, ct))), ct);
        });

    // ------------------------------------------------------------------ commun

    /// <summary>VMs of a bulk action: the datacenter, the allowed VMs (re-read) and the scope refusals, in the requested order.</summary>
    private sealed record Batch(DatacenterDto Dc, string Tool, IReadOnlyList<GuestContext> Guests, IReadOnlyList<BulkPowerItemResult> Refused)
    {
        public IReadOnlyList<GuestTarget> Targets => [.. Guests.Select(g => new GuestTarget { DatacenterId = Dc.Id, VmId = g.Guest.VmId, Name = g.Guest.Name })];
    }

    /// <summary>
    ///     Checks of the mirrored action (server, roles, token, rate limit), then the VMs like the action: bounded in number, then allowed for each
    ///     function (<see cref="IInfraScope.SplitAsync" />); none allowed: the refusal of a single VM, traced. Each allowed VM is re-read.
    /// </summary>
    private async Task<Batch> BatchAsync(string datacenter, int[] vmIds, string[] functions, CancellationToken ct, bool lot = false,
        [CallerMemberName] string method = "")
    {
        var tool = McpMirrors.ToolName(GetType(), method);
        var mirror = McpMirrors.Of(GetType(), method);
        var dc = await gate.DatacenterAsync(datacenter, ct, tool);
        await gate.CheckAsync(mirror, new McpTarget(dc.Id), tool, mirror.RateLimit is "strict" or "bulk", ct);
        List<GuestTarget> requested = [.. vmIds.Distinct().Select(id => new GuestTarget { DatacenterId = dc.Id, VmId = id })];
        var allowed = lot ? guests.CheckLotTargets(requested) : guests.CheckBulkTargets(requested);
        var refused = new List<BulkPowerItemResult>();
        foreach (var function in functions)
        {
            var (kept, left) = await scope.SplitAsync(function, allowed, ct);
            allowed = kept;
            refused.AddRange(left);
        }

        // Each allowed VM re-read; a VM that does not exist (the "all" scope re-reads nothing) is set aside like an out-of-scope VM.
        var found = new List<GuestContext>();
        foreach (var target in allowed)
        {
            try
            {
                found.Add(await gate.GuestAsync(dc.Id, target.VmId, ct));
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                refused.Add(new BulkPowerItemResult
                {
                    DatacenterId = dc.Id, VmId = target.VmId, Error = new ErrorDetail { Code = ApiErrorCodes.NotFound, Message = ex.Message }
                });
            }
        }

        if (found.Count == 0)
        {
            var denied = GuestScopeRefusals.Denied(refused);
            throw await gate.RefusedAsync(tool, denied.StatusCode, denied.Message);
        }

        return new Batch(dc, tool, found, refused);
    }

    /// <summary>
    ///     Preview then action: without previewId (or outdated), the preview and its identifier, nothing is done; with it, the retyped text if one is needed
    ///     (refusal traced, nothing is requested), the set-aside VMs traced as in the API, then the action under the arming of each VM.
    /// </summary>
    private async Task<string> MassAsync(Batch batch, string what, IReadOnlyList<McpMassItem> items, IReadOnlyList<string> aside, string? previewId,
        string? choice, bool option, (string Expected, bool Typed)? confirm, IReadOnlyList<McpGesture> gestures, Func<Task<string>> act, CancellationToken ct,
        bool armFirst = true, int uncounted = 0)
    {
        var id = InfraMcpRules.MassPreviewId(batch.Tool, batch.Dc.Id, items, choice, option);
        if (!McpPreviewRules.Check(id, previewId))
            return (string.IsNullOrWhiteSpace(previewId) ? "" : Messages.Mcp_SMasse_PreviewChanged + Environment.NewLine)
                   + InfraMcpRules.MassPreview(what, batch.Dc.Name, items, aside, batch.Refused.Count + uncounted, id, confirm?.Expected, InfraMcpRules.DefaultLimit);
        if (confirm is { Typed: false } refusedConfirm)
            throw await gate.RefusedAsync(batch.Tool, StatusCodes.Status400BadRequest, string.Format(C, Messages.Error_Mcp_EcrVm_KeyNotConfirmed, refusedConfirm.Expected));
        foreach (var item in batch.Refused)
            await gate.RefusedAsync(batch.Tool, item.Error?.Code == ApiErrorCodes.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status403Forbidden,
                string.Format(C, Messages.Mcp_SMasse_VmRefused, item.VmId, item.DatacenterId, item.Error?.Message));
        return await gate.RunArmedAsync(gestures, () => RefusedAsAuditedAsync(act, batch.Tool), ct, armFirst);
    }

    /// <summary>
    ///     Action of a tool (Tools, function on the whole datacenter: the person sees all its VMs): preview then action like
    ///     <see cref="MassAsync" />; a requested VM missing from the tool's preview is counted among those set aside.
    /// </summary>
    private Task<string> ToolMassAsync(DatacenterDto dc, string what, IReadOnlyList<McpMassItem> items, IReadOnlyList<string> aside, string? previewId,
        string? choice, bool option, IReadOnlyList<McpGesture> gestures, Func<Task<string>> act, CancellationToken ct, int refused = 0,
        [CallerMemberName] string method = "") =>
        MassAsync(new Batch(dc, McpMirrors.ToolName(GetType(), method), [], []), what, items, aside, previewId, choice, option, null, gestures, act, ct,
            uncounted: refused);

    /// <summary>
    ///     Datacenter of a tool: checks of the mirrored action (function on the whole datacenter, or on <paramref name="node" /> when the action
    ///     is checked on the node; <paramref name="scopeTool" />: the tool of the route, for a key restricted to one tool), rate limit, refusals traced.
    /// </summary>
    private async Task<DatacenterDto> ToolsDatacenterAsync(string datacenter, CancellationToken ct, string? scopeTool = null, string? node = null,
        [CallerMemberName] string method = "")
    {
        var tool = McpMirrors.ToolName(GetType(), method);
        var mirror = McpMirrors.Of(GetType(), method);
        var dc = await gate.DatacenterAsync(datacenter, ct, tool);
        await gate.CheckAsync(mirror, new McpTarget(dc.Id, Node: node, Tool: scopeTool), tool, true, ct);
        return dc;
    }

    private Task<string> PowerAsync(string datacenter, int[] vmIds, string action, bool forceStop, int? timeoutSeconds, string? previewId,
        Func<BulkPowerRequest, string, Task<string>> act, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmPower], ct, method: method);
            var power = Enum.Parse<PowerAction>(action);
            var gesture = power switch
            {
                PowerAction.Start => TokenArmingRules.Start,
                PowerAction.Shutdown => TokenArmingRules.Shutdown,
                PowerAction.Stop => TokenArmingRules.Stop,
                PowerAction.Reboot => TokenArmingRules.Reboot,
                PowerAction.Reset => TokenArmingRules.Reset,
                PowerAction.Suspend => TokenArmingRules.Suspend,
                _ => TokenArmingRules.Resume
            };
            var forced = power == PowerAction.Shutdown && forceStop;
            var gestures = VmGestures(batch, gesture).Concat(forced ? VmGestures(batch, TokenArmingRules.Stop) : []).ToList();
            var request = new BulkPowerRequest { Action = power, Targets = batch.Targets, ForceStop = forceStop, TimeoutSeconds = timeoutSeconds };
            return await MassAsync(batch, Label(gesture), Status(batch), [], previewId, $"{action}|{timeoutSeconds}", forceStop, null, gestures,
                () => act(request, Label(gesture)), ct);
        });

    private Task<string> HaAsync(string datacenter, int[] vmIds, string action, string? previewId, Func<BulkHaRequest, string, Task<string>> act,
        CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, [Capabilities.VmHa], ct, method: method);
            var ha = Enum.Parse<BulkHaAction>(action);
            var gesture = ha == BulkHaAction.Remove ? TokenArmingRules.HaRemove : TokenArmingRules.Ha;
            var items = batch.Guests.Select(g => new McpMassItem(g.Guest.Name, g.Guest.VmId, g.Guest.HaState ?? "—")).ToList();
            return await MassAsync(batch, Label(gesture), items, [], previewId, action, false, null, VmGestures(batch, gesture),
                () => act(new BulkHaRequest { Action = ha, Targets = batch.Targets }, Label(gesture)), ct);
        });

    /// <summary>
    ///     Latest snapshot of each one: the preview names the snapshot of each VM (and those left aside); the action requires the screen's text
    ///     (VM name, or "… N VM") and goes ahead on the snapshots seen, rechecked by the service.
    /// </summary>
    private Task<string> SnapshotLastAsync(string datacenter, int[] vmIds, SnapshotLastAction action, string[] functions, string[] gestureIds,
        string? previewId, string? confirmName, CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var batch = await BatchAsync(datacenter, vmIds, functions, ct, method: method);
            var plan = await guests.PlanSnapshotLastAsync(batch.Targets, action, ct);
            var names = plan.Items.Select(i => i.Name).ToList();
            var items = plan.Items.Select(i => new McpMassItem(i.Name, i.VmId, i.Snapshot)).ToList();
            var aside = plan.Skipped.Select(s => $"{s.Name} ({s.VmId}) : {s.Reason}").ToList();
            var gestures = gestureIds.SelectMany(g => plan.Items.Select(i => new McpGesture(batch.Guests.First(x => x.Guest.VmId == i.VmId).Datacenter, g, i.VmId)))
                .ToList();
            var what = Label(gestureIds[0]);
            // Nothing to do (no snapshot): no text to retype, the service refuses like the API.
            (string, bool)? confirm = names.Count == 0 ? null : (SnapshotLastRules.ConfirmText(names, action), SnapshotLastRules.Confirmed(confirmName, names, action));
            return await MassAsync(batch, what, items, aside, previewId, action.ToString(), false, confirm, gestures, () => JobOfAsync(what, guests.BulkSnapshotLastJobAsync(
                    new BulkSnapshotLastRequest { Targets = batch.Targets, Action = action, Confirm = confirmName?.Trim() ?? "", Seen = plan.Items }, gate.User, ct)), ct);
        });

    private static IReadOnlyList<McpMassItem> Status(Batch batch) =>
        [.. batch.Guests.Select(g => new McpMassItem(g.Guest.Name, g.Guest.VmId, GuestFacts.StatusLabel(g.Guest.Status)))];

    private static IReadOnlyList<McpGesture> VmGestures(Batch batch, string gesture) =>
        [.. batch.Guests.Select(g => new McpGesture(g.Datacenter, gesture, g.Guest.VmId))];

    private static CpuBulkRequest CpuRequest(int[] vmIds, string? cpuType, int? sockets, int? cores, double? cpuLimit, int? cpuUnits, string mode, bool rebootOnly) =>
        new()
        {
            VmIds = [.. vmIds.Distinct()], CpuType = string.IsNullOrWhiteSpace(cpuType) ? null : cpuType.Trim(), Sockets = sockets, Cores = cores,
            CpuLimit = cpuLimit, CpuUnits = cpuUnits, Mode = Enum.Parse<CpuBulkMode>(mode), RebootOnly = rebootOnly
        };

    /// <summary>Lines of the bulk CPU preview (what will happen to each VM and why), and the choice that goes into its identifier.</summary>
    private static (IReadOnlyList<McpMassItem> Items, string Choice) CpuItems(CpuBulkPreviewDto preview, CpuBulkRequest request) =>
        ([.. preview.Items.Select(i => new McpMassItem(i.Name, i.VmId, Outcome(i.Outcome) + (string.IsNullOrWhiteSpace(i.Reason) ? "" : ", " + i.Reason)))],
            string.Create(CultureInfo.InvariantCulture,
                $"{request.CpuType}|{request.Sockets}|{request.Cores}|{request.CpuLimit}|{request.CpuUnits}|{request.Mode}|{request.RebootOnly}"));

    /// <summary>Outcome of a VM in the language of the call (raw "AtStart" in a French sentence).</summary>
    private static string Outcome(CpuBulkOutcome outcome) => InfraMcpRules.ValueLabel(typeof(CpuBulkOutcome), outcome.ToString()) ?? outcome.ToString();

    private static string Label(string gesture) => TokenArmingRules.FindGesture(gesture)?.Label ?? gesture;

    private static string JobText(string what, JobDto job) => InfraMcpRules.Job(what, job) + string.Format(C, Messages.Mcp_EcrVm_JobId, job.Id);

    private static async Task<string> JobOfAsync(string what, Task<JobDto> job) => JobText(what, await job);

    /// <summary>Refusal of the service (right, unknown object): traced under "MCP outil", then returned; a locked datacenter is left to the arming.</summary>
    private async Task<string> RefusedAsAuditedAsync(Func<Task<string>> act, string? tool = null, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(tool ?? McpMirrors.ToolName(GetType(), method), ex.StatusCode, ex.Message);
        }
    }
}
