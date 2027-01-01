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
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp;

/// <summary>
///     Actions on the infrastructure through the MCP server: life cycle of a VM, backups, snapshots, resources, create, clone,
///     migrate, move, delete. Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />), its
///     rate limit, then arming as in the UI (<see cref="InfraMcpGate" />), and calls the same service as the screen: audit under the number
///     of the action, veto of ProxmoxClient.SendAsync, capacity safeguards, VM lock.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed partial class InfraMcpGestures(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    IGuestLockWaiter locks,
    INewVmService newVms,
    IGuestDeleteService deletes,
    IRelocationService relocations,
    IClusterConfigService config,
    IInventoryService inventory,
    IGuestPackagesService packages,
    IDockerService docker,
    INetworkAlignmentService alignment,
    IHealthFixService fixes,
    ICertificatesService certificates,
    ISondesService probes,
    IClientRegistry clients,
    IAccessContext access,
    IResourceScope resources,
    IWebCertificateStore webCertificate,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    TimeProvider time,
    ILogger<InfraMcpGestures> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Vm = InfraMcpTools.VmIdHelp;
    internal const string Arming = " On production: approval link first, then call again.";
    private const string Typed = "The VM name (any case) or its VMID, typed by the user to confirm (never filled in by you).";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    // ------------------------------------------------------------------ cycle de vie

    [McpServerTool(Name = "start_guest", Title = "Start a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Start a VM or container." + Arming + " Returns the Proxmox task to follow.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> StartGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Start, TokenArmingRules.Start, Messages.Mcp_What_Power_Start, ct);

    [McpServerTool(Name = "shutdown_guest", Title = "Shut down a VM", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Shut down a VM or container cleanly (ACPI or guest agent, forced stop after the configured delay)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> ShutdownGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Shutdown, TokenArmingRules.Shutdown, Messages.Mcp_What_Power_Shutdown, ct);

    [McpServerTool(Name = "reboot_guest", Title = "Reboot a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Reboot a VM or container cleanly; pending configuration is applied." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> RebootGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Reboot, TokenArmingRules.Reboot, Messages.Mcp_What_Power_Reboot, ct);

    [McpServerTool(Name = "stop_guest", Title = "Force stop a VM", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Force stop a VM or container at once, like pulling the power cord. Prefer shutdown_guest." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> StopGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Stop, TokenArmingRules.Stop, Messages.Mcp_What_Power_Stop, ct);

    [McpServerTool(Name = "suspend_guest", Title = "Suspend a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Suspend (pause) a running VM or container; resume_guest starts it again." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> SuspendGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Suspend, TokenArmingRules.Suspend, Messages.Mcp_What_Power_Suspend, ct);

    [McpServerTool(Name = "resume_guest", Title = "Resume a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Resume a suspended VM or container." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.PowerAsync))]
    public Task<string> ResumeGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct) =>
        PowerAsync(datacenter, vmId, PowerAction.Resume, TokenArmingRules.Resume, Messages.Mcp_What_Power_Resume, ct);

    // ------------------------------------------------------------------ sauvegardes

    [McpServerTool(Name = "backup_guest", Title = "Back up a VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Back up (vzdump) one VM or container now; storage and mode default to the datacenter's. Only 'stop' mode needs arming on production. Returns the task.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.BackupAsync))]
    public Task<string> BackupGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup storage (see list_guest_backups). Omit for the default.")] [MaxLength(64)] string? storage = null,
        [Description("'snapshot' (no downtime), 'suspend' or 'stop'. Omit for the default.")] [AllowedValues("snapshot", "suspend", "stop")]
        string? mode = null,
        [Description("Note kept with the backup.")] [MaxLength(200)] string? notes = null,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Backup, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.Backup, token => guests.BackupAsync(guest.Datacenter.Id, vmId, new BackupRequest
            {
                Storage = storage?.Trim() ?? "",
                Mode = mode is null ? null : Enum.Parse<BackupMode>(mode, true),
                Notes = notes
            }, user, token), false, ct), guest => Format(Messages.Mcp_What_Backup, guest), ct, armFirst: false);

    [McpServerTool(Name = "add_guest_to_backup_job", Title = "Add a VM to a backup job", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Add one VM or container to a scheduled backup job (see list_backup_jobs); the rest of the job is unchanged." + Arming)]
    [McpMirror(typeof(ClusterConfigController), nameof(ClusterConfigController.UpdateBackupJobAsync))]
    public Task<string> AddGuestToBackupJobAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup job id (see list_backup_jobs).")] [Required] [MaxLength(64)] string job,
        CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            var jobs = await config.GetBackupJobsAsync(dc.Id, ct);
            var target = jobs.Jobs.FirstOrDefault(j => string.Equals(j.Id, job.Trim(), StringComparison.Ordinal))
                         ?? throw new McpException(string.Format(C, Messages.Error_Mcp_BackupJobUnknown, job.Trim()));
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.BackupJob, vmId)], async () =>
            {
                await config.SaveBackupJobAsync(dc.Id, target.Id, BackupCoverageRules.WithGuests(target, [vmId]), gate.User, ct);
                return string.Format(C, Messages.Mcp_Op_Saved, string.Format(C, Messages.Mcp_What_BackupJob, guest.DisplayName, target.Id));
            }, ct);
        });

    [McpServerTool(Name = "restore_guest", Title = "Restore a VM from a backup", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Restore a backup over the VM itself (disks and configuration replaced); the VM must be stopped. Cannot be undone: the user types the VM name as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RestoreAsync))]
    public Task<string> RestoreGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup volume id (see list_guest_backups).")] [Required] [MaxLength(512)] string volId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        [Description("Storage for all the disks. Omit to keep the original storages.")] [MaxLength(64)] string? storage = null,
        [Description("Start the VM once restored.")] bool startAfter = false,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Restore, async (guest, user) =>
        {
            if (!string.IsNullOrWhiteSpace(storage))
                await resources.EnsureStorageAsync(Capabilities.VmBackups, guest.Datacenter.Id, storage, ct);
            return await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.Restore, token => guests.RestoreAsync(guest.Datacenter.Id, vmId,
                new RestoreRequest { VolId = volId.Trim(), Storage = storage?.Trim(), ConfirmName = confirmName.Trim(), StartAfter = startAfter }, user, token),
                false, ct);
        }, guest => Format(Messages.Mcp_What_Restore, guest), ct, confirm: confirmName);

    // ------------------------------------------------------------------ snapshots

    [McpServerTool(Name = "create_snapshot", Title = "Take a snapshot", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Take a snapshot of a VM or container." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.CreateSnapshotAsync))]
    public Task<string> CreateSnapshotAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Snapshot name: letters, digits, '-' or '_', starting with a letter.")] [Required] [MaxLength(40)] string snapshot,
        [Description("Description.")] [MaxLength(200)] string? description = null,
        [Description("Include the RAM (running QEMU VM only).")] bool includeRam = false,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Snapshot, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.SnapshotCreate, token => guests.CreateSnapshotAsync(guest.Datacenter.Id, vmId,
                new SnapshotCreateRequest { Name = snapshot.Trim(), Description = description, IncludeRam = includeRam }, user, token), false, ct),
            guest => string.Format(C, Messages.Mcp_What_Snapshot, guest.DisplayName, snapshot.Trim()), ct, note: Messages.Mcp_Note_SnapshotRunning);

    [McpServerTool(Name = "create_snapshots", Title = "Take a snapshot of several VMs", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Take the same snapshot of several VMs or containers of one datacenter (bulk bar): a job, one step per VM, a failure does not stop the others; templates skipped." + Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.BulkSnapshotJobAsync))]
    public Task<string> CreateSnapshotsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMIDs of the VMs or containers.")] [Required] [MinLength(1)] [MaxLength(TokenArmingRules.MaxObjects)] int[] vmIds,
        [Description("Snapshot name: letters, digits, '-' or '_', starting with a letter (e.g. snap-20261022-2314).")] [Required] [MaxLength(40)] string snapshot,
        [Description("Description.")] [MaxLength(200)] string? description = null,
        [Description("Include the RAM (running QEMU VMs only).")] bool includeRam = false,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            // Name and description checked before anything: a refused action does not even ask for arming.
            if ((BulkSnapshotRules.NameError(snapshot) ?? Entities.Validation.ProxmoxValidator.Description(description)) is { } invalid)
                throw ApiException.Validation(invalid);
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            var ids = vmIds.Distinct().ToList();
            // Each VM checked as the controller does VM by VM (rights, function); the rate limit is counted once, as one call.
            for (var i = 0; i < ids.Count; i++)
                await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, ids[i]), Tool(), i == 0, ct);
            // A template takes no snapshot (Proxmox refuses it): set aside before anything, as the inventory bar does, and named.
            var found = new List<GuestContext>();
            foreach (var target in guests.CheckBulkTargets([.. ids.Select(id => new GuestTarget { DatacenterId = dc.Id, VmId = id })]))
                found.Add(await gate.GuestAsync(dc.Id, target.VmId, ct));
            var kept = found.Where(g => BulkSnapshotRules.Eligible([g.Guest]).Count > 0).ToList();
            var skipped = found.Except(kept).Select(g => g.DisplayName).ToList();
            if (kept.Count == 0)
                throw new McpException(Messages.Error_Mcp_SnapshotTemplatesOnly);
            List<GuestTarget> targets = [.. kept.Select(g => new GuestTarget { DatacenterId = dc.Id, VmId = g.Guest.VmId, Name = g.Guest.Name })];
            var gestures = kept.Select(g => new McpGesture(g.Datacenter, TokenArmingRules.Snapshot, g.Guest.VmId)).ToList();
            var note = skipped.Count == 0 ? "" : " " + string.Format(C, Messages.Mcp_Note_TemplatesSkipped, string.Join(", ", skipped));
            return await gate.RunArmedAsync(gestures, async () =>
                InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_BulkSnapshot, targets.Count, snapshot.Trim()), await guests.BulkSnapshotJobAsync(new BulkSnapshotRequest
                {
                    Targets = targets, Name = snapshot, Description = description, IncludeRam = includeRam
                }, gate.User, ct)) + note, ct);
        });

    [McpServerTool(Name = "rollback_snapshot", Title = "Roll back to a snapshot", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Roll a VM or container back to one of its snapshots (see list_snapshots): everything since is lost. Ask the user to type " +
                 "the VM name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RollbackSnapshotAsync))]
    public Task<string> RollbackSnapshotAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Snapshot name (see list_snapshots).")] [Required] [MaxLength(40)] string snapshot,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        [Description("Start the VM after the rollback (snapshot without RAM).")] bool startAfter = false,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Rollback, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.SnapshotRollback, token => guests.RollbackSnapshotAsync(guest.Datacenter.Id,
                vmId, snapshot.Trim(), new SnapshotRollbackRequest { ConfirmName = confirmName.Trim(), StartAfter = startAfter }, user, token), false, ct),
            guest => string.Format(C, Messages.Mcp_What_Rollback, guest.DisplayName, snapshot.Trim()), ct, confirm: confirmName,
            note: startAfter ? null : Messages.Mcp_Note_RollbackStopped);

    [McpServerTool(Name = "delete_snapshot", Title = "Delete a snapshot", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete one snapshot of a VM or container (see list_snapshots). Ask the user to type the VM name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.DeleteSnapshotAsync))]
    public Task<string> DeleteSnapshotAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Snapshot name (see list_snapshots).")] [Required] [MaxLength(40)] string snapshot,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.SnapshotDelete, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.SnapshotDelete, token => guests.DeleteSnapshotAsync(guest.Datacenter.Id,
                vmId, snapshot.Trim(), confirmName.Trim(), user, token), false, ct),
            guest => string.Format(C, Messages.Mcp_What_SnapshotDelete, guest.DisplayName, snapshot.Trim()), ct, confirm: confirmName);

    // ------------------------------------------------------------------ ressources

    [McpServerTool(Name = "set_guest_resources", Title = "Change RAM and CPU", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the RAM and/or CPU of a VM or container, like the Configuration card of the VM sheet. A change that needs a restart " +
                 "stays pending (see get_guest) until reboot_guest." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateConfigAsync))]
    public Task<string> SetGuestResourcesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("RAM in MiB (e.g. 4096), 128 at least. Omit to keep.")] [Range(128, 8 * 1024 * 1024)] long? memoryMb = null,
        [Description("Cores per socket, 1 to 256. Omit to keep.")] [Range(1, 256)] int? cores = null,
        [Description("Sockets (VM only), 1 to 4. Omit to keep.")] [Range(1, 4)] int? sockets = null,
        CancellationToken ct = default)
    {
        if (memoryMb is null && cores is null && sockets is null)
            return Task.FromException<string>(new McpException(Messages.Error_Mcp_NoChange));
        return GuestGestureAsync(datacenter, vmId, TokenArmingRules.Config, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.UpdateConfig, token => guests.UpdateConfigAsync(guest.Datacenter.Id, vmId,
                new GuestConfigUpdateRequest { MemoryMb = memoryMb, Cores = cores, Sockets = sockets }, user, token), false, ct),
            guest => Format(Messages.Mcp_What_Config, guest), ct);
    }

    [McpServerTool(Name = "get_guest_balloon", Title = "Get the dynamic RAM of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Dynamic RAM (ballooning) of a VM: state, current and proposed minimum, RAM that could be reclaimed. Containers have none.")]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.GetBalloonAsync))]
    public Task<string> GetGuestBalloonAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), false, ct);
            return InfraMcpRules.BalloonText(await guests.GetBalloonAsync(dc.Id, vmId, ct));
        });

    [McpServerTool(Name = "set_guest_balloon", Title = "Set the minimum RAM of a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the ballooning minimum memory of a VM without restart (Activate on the VM sheet); RAM given back only above about 80 % host use (get_guest_balloon)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetBalloonAsync))]
    public Task<string> SetGuestBalloonAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Minimum memory in MiB, from 256 to the VM RAM.")] [Range(BalloonRules.MinimumFloorMb, 8 * 1024 * 1024)] long minimumMb,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Config, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.SetBalloon, token => guests.SetBalloonAsync(guest.Datacenter.Id, vmId, minimumMb, user, token),
                false, ct), guest => Format(Messages.Mcp_What_Balloon, guest), ct);

    [McpServerTool(Name = "balloon_now", Title = "Reclaim the RAM of a VM now", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Force the balloon of a VM down to a target right now (QEMU monitor), like 'Reclaim now' on the VM sheet. Needs the monitor " +
                 "privilege of the Proxmox token." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.BalloonNowAsync))]
    public Task<string> BalloonNowAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Target memory in MiB.")] [Range(64, 8 * 1024 * 1024)] long targetMb, CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Config, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.BalloonNow, token => guests.BalloonNowAsync(guest.Datacenter.Id, vmId, targetMb, user, token),
                false, ct), guest => Format(Messages.Mcp_What_Balloon, guest), ct);

    [McpServerTool(Name = "set_guest_network", Title = "Change a network card", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a VM or CT network card: bridge and VLAN (model, MAC kept), CT IP (CIDR or dhcp) and gateway. Pass the current bridge and VLAN to keep them (get_guest)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateConfigAsync))]
    public Task<string> SetGuestNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Card key: net0, net1...")] [Required] [RegularExpression("^net[0-9]{1,2}$")] string nic,
        [Description("Bridge name (vmbr0, a VNet...).")] [Required] [MaxLength(64)] string bridge,
        [Description("VLAN tag 1 to 4094; omit for none.")] [Range(1, 4094)] int? vlan = null,
        [Description("Container only: IPv4 in CIDR or 'dhcp'; omit to keep.")] [MaxLength(64)] string? ip = null,
        [Description("Container only: IPv4 gateway; empty text removes it, omit to keep.")] [MaxLength(64)] string? gateway = null,
        CancellationToken ct = default)
    {
        var request = new GuestConfigUpdateRequest
        {
            Networks = [new NetworkUpdate { Key = nic, Bridge = bridge.Trim(), VlanTag = vlan, Ip = ip?.Trim(), Gateway = gateway?.Trim() }]
        };
        // Address and gateway checked before arming: a refused value does not cause arming for nothing.
        return GuestGestureAsync(datacenter, vmId, TokenArmingRules.Config, async (guest, user) =>
            {
                foreach (var network in request.Networks)
                    await resources.EnsureNetworkAsync(Capabilities.VmConfig, guest.Datacenter.Id, network.Bridge, network.VlanTag, ct);
                return await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.UpdateConfig, token => guests.UpdateConfigAsync(guest.Datacenter.Id, vmId,
                    request, user, token), false, ct);
            },
            guest => Format(Messages.Mcp_What_Network, guest), ct, invalid: Entities.Validation.ProxmoxValidator.GuestConfig(request));
    }

    [McpServerTool(Name = "restart_container", Title = "Restart a Docker container", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Restart a Docker container (docker restart) of a VM or LXC registered as a Docker host, like the Restart button of the Docker page. " +
                 "A job; follow it with list_tasks." + Arming)]
    [McpMirror(typeof(DockerHostController), nameof(DockerHostController.PowerAsync))]
    public Task<string> RestartContainerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the Docker host (the VM or LXC that runs Docker).")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Container name, as in docker ps.")] [Required] [MaxLength(128)] string container, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            // Name checked before arming: the request and its approval name this container, not another one of the VM.
            if (!TokenArmingRules.IsDockerName(container.Trim()))
                throw new McpException(Messages.Error_Mcp_DockerName);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.DockerRestart, vmId, container.Trim())], async () =>
                InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_DockerRestart, container.Trim()), await docker.RunAsync(dc.Id, vmId,
                    new DockerActionRequest { Kind = DockerTargetKind.Container, Name = container.Trim(), Action = DockerAction.Restart }, true, false, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "add_guest_disk", Title = "Add a disk", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a new empty disk to a VM, on a storage of its node, at the first free slot of its bus." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddDiskAsync))]
    public Task<string> AddGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Storage of the VM's node (see get_new_vm_options).")] [Required] [MaxLength(64)] string storage,
        [Description("Size in GiB.")] [Range(DiskAddRules.MinGb, DiskAddRules.MaxGb)] int sizeGb,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.AddDisk, async (guest, user) =>
        {
            await resources.EnsureStorageAsync(Capabilities.VmConfig, guest.Datacenter.Id, storage, ct);
            return await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.AddDisk, token => guests.AddDiskAsync(guest.Datacenter.Id, vmId,
                new AddDiskRequest { Storage = storage.Trim(), SizeGb = sizeGb }, user, token), false, ct);
        },
            guest => string.Format(C, Messages.Mcp_What_AddDisk, guest.DisplayName, sizeGb), ct);

    [McpServerTool(Name = "add_guest_network", Title = "Add a network card", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a new network card to a VM or container, at the first free netN, like Add a network card of the VM sheet: " +
                 "bridge or VNet, optional VLAN tag (refused on a VNet), model (VM only) and firewall." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddNetworkAsync))]
    public Task<string> AddGuestNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Bridge name (vmbr0, a VNet...).")] [Required] [MaxLength(64)] string bridge,
        [Description("VLAN tag 1 to 4094; omit for none.")] [Range(1, 4094)] int? vlan = null,
        [Description("VM only: virtio (default), e1000, vmxnet3 or rtl8139.")] [MaxLength(16)] string? model = null,
        [Description("Enable the Proxmox firewall on the card (default false).")] bool firewall = false, CancellationToken ct = default)
    {
        var request = new AddNetworkRequest { Bridge = bridge.Trim(), VlanTag = vlan, Model = string.IsNullOrWhiteSpace(model) ? "virtio" : model.Trim(), Firewall = firewall };
        // Bridge, VLAN and template checked before arming: a refused value does not cause arming for nothing.
        return GuestGestureAsync(datacenter, vmId, TokenArmingRules.AddNetwork, async (guest, user) =>
            {
                await resources.EnsureNetworkAsync(Capabilities.VmConfig, guest.Datacenter.Id, request.Bridge, request.VlanTag, ct);
                return await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.AddNetwork,
                    token => guests.AddNetworkAsync(guest.Datacenter.Id, vmId, request, user, token), false, ct);
            },
            guest => string.Format(C, Messages.Mcp_What_AddNetwork, guest.DisplayName, request.Bridge), ct, invalid: Entities.Validation.ProxmoxValidator.AddNetwork(request));
    }

    // ------------------------------------------------------------------ life cycle: create, clone, migrate, move, delete

    [McpServerTool(Name = "create_vm", Title = "Create a VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a VM (New VM window): from a cloud-init template or an ISO, on a VNet with a fixed IP (octet) or a bridge (vlan, ip, gateway). See get_new_vm_options. Starts a job (list_tasks)." + Arming)]
    [McpMirror(typeof(NewVmController), nameof(NewVmController.CreateAsync))]
    public Task<string> CreateVmAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VM name: letters, digits and '-'.")] [Required] [MaxLength(63)] string name,
        [Description("Node name.")] [Required] [MaxLength(64)] string node,
        [Description("Disk storage on that node.")] [Required] [MaxLength(64)] string storage,
        [Description("Number of vCPU.")] [Range(1, 512)] int cores,
        [Description("RAM in GiB.")] [Range(1, 4096)] int memoryGb,
        [Description("System disk in GiB.")] [Range(1, 65536)] int diskGb,
        [Description("VMID of a ready cloud-init template. Give template or iso.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int? template = null,
        [Description("ISO volume id (e.g. local:iso/debian.iso). Give template or iso.")] [MaxLength(256)] string? iso = null,
        [Description("Cloud-init user (template only). Omit for the template's usual account, as in the New VM window.")] [MaxLength(32)] string? cloudInitUser = null,
        [Description("SSH public keys for cloud-init (template only).")] string[]? sshKeys = null,
        [Description("Start the VM once created (default true).")] bool start = true,
        [Description("Proxmox pool for the new VM (see get_new_vm_options). Omit for none.")] [MaxLength(64)] string? pool = null,
        [Description("Tags: lowercase letters, digits and - _ + . (see get_new_vm_options for the existing ones).")] string[]? tags = null,
        [Description("VNet name. Give vnet (with octet) or bridge.")] [MaxLength(64)] string? vnet = null,
        [Description("VNet only: last number of the fixed IP on the VNet (see get_new_vm_options for a free one).")] [Range(1, 254)] int? octet = null,
        [Description("Bridge of the node (vmbr0...), instead of a VNet; the VMID is the next free one.")] [MaxLength(64)] string? bridge = null,
        [Description("Bridge only: VLAN tag 1 to 4094; omit for none.")] [Range(1, 4094)] int? vlan = null,
        [Description("Bridge only: 'dhcp' (default) or IPv4 in CIDR (10.0.0.5/24), with a ready template.")] [MaxLength(64)] string? ip = null,
        [Description("Bridge only, with a fixed ip: IPv4 gateway.")] [MaxLength(64)] string? gateway = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id), Tool(), true, ct);
            var onBridge = EnsureOneNetwork(vnet, octet, bridge, vlan, ip, gateway);
            // Neither template nor ISO: say so, instead of "ISO introuvable sur ce nœud" (after the scope: an out-of-scope refusal is traced).
            if (template is null && string.IsNullOrWhiteSpace(iso))
                throw new McpException(Messages.Error_Mcp_VmSourceMissing);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var request = new NewVmRequest
            {
                Name = name.Trim(), Node = node.Trim(), Storage = storage.Trim(), Vnet = onBridge ? "" : vnet!.Trim(), Octet = octet ?? 0,
                Bridge = onBridge ? bridge!.Trim() : null, VlanTag = vlan, Ip = ip?.Trim(), Gateway = gateway?.Trim(), Cores = cores, MemoryGb = memoryGb,
                DiskGb = diskGb, Template = template, Iso = iso?.Trim() ?? "", CloudInitUser = cloudInitUser?.Trim() ?? "", CloudInitKeys = sshKeys ?? [],
                Start = start, Pool = TextRules.NullIfBlank(pool), Tags = tags ?? []
            };
            return await gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.Create, null, request.Name)], async () =>
                InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_Create, request.Name), await newVms.CreateAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "clone_guest", Title = "Clone a VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Clone a VM or container (full clone; linked clone from a template only) to a new VMID, on a node and storage." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.CloneAsync))]
    public Task<string> CloneGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("VMID of the source.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Name of the clone.")] [Required] [MaxLength(63)] string name,
        [Description("Free VMID for the clone.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int newVmId,
        [Description("Target node. Omit for the source's.")] [MaxLength(64)] string? targetNode = null,
        [Description("Target storage. Omit for the source's.")] [MaxLength(64)] string? storage = null,
        [Description("Linked clone (source must be a template).")] bool linked = false,
        [Description("Pool of the clone. Omit for the source's (required for an object-group account if the source has none of hers).")] [MaxLength(64)] string? pool = null,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Clone, async (guest, user) =>
            // Scope of the clone (storage, node, pool, networks) rechecked by NewVmService.CloneAsync, like the API.
            await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.Clone, token => newVms.CloneAsync(guest.Datacenter.Id, vmId, new CloneRequest
            {
                Name = name.Trim(), VmId = newVmId, TargetNode = targetNode?.Trim(), Storage = storage?.Trim(), Linked = linked, Pool = pool?.Trim()
            }, user, token), false, ct), guest => string.Format(C, Messages.Mcp_What_Clone, guest.DisplayName, name.Trim()), ct);

    [McpServerTool(Name = "migrate_guest", Title = "Migrate a VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Migrate a VM or container to another node of the same datacenter (live if running). Refused if the target lacks RAM " +
                 "(reserve included)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.MigrateAsync))]
    public Task<string> MigrateGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Target node name (see list_nodes).")] [Required] [MaxLength(64)] string targetNode,
        [Description("Also copy local disks.")] bool withLocalDisks = false,
        [Description("Target storage for local disks. Omit for the default.")] [MaxLength(64)] string? targetStorage = null,
        CancellationToken ct = default) =>
        GuestGestureAsync(datacenter, vmId, TokenArmingRules.Migrate, async (guest, user) =>
        {
            // Storage named for the local disks: one of its object groups, like the API.
            if (!string.IsNullOrWhiteSpace(targetStorage))
                await resources.EnsureStorageAsync(Capabilities.VmMigrate, guest.Datacenter.Id, targetStorage.Trim(), ct);
            return await locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.Migrate, token => guests.MigrateAsync(guest.Datacenter.Id, vmId, new MigrateRequest
            {
                TargetNode = targetNode.Trim(), WithLocalDisks = withLocalDisks, TargetStorage = targetStorage?.Trim()
            }, user, token), false, ct);
        }, guest => string.Format(C, Messages.Mcp_What_Migrate, guest.DisplayName, targetNode.Trim()), ct,
            target: targetNode.Trim());

    [McpServerTool(Name = "relocate_guest", Title = "Relocate a VM to another datacenter", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Move a VM or container to another datacenter (Relocate window): a job, the original kept stopped a few days. A card whose VLAN is missing there is refused. Both may ask arming." + Arming)]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.StartAsync))]
    public Task<string> RelocateGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Destination datacenter id, name or number.")] [Required] [MaxLength(64)] string destination,
        [Description("Destination node. Omit for the suggested one.")] [MaxLength(64)] string? node = null,
        [Description("Destination storage. Omit for the suggested one.")] [MaxLength(64)] string? storage = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            var to = await gate.DatacenterAsync(destination, ct, Tool());
            var arrival = await inventory.GetDatacenterAsync(to.Id, ct);
            McpGesture[] gestures =
            [
                new(guest.Datacenter, TokenArmingRules.Relocate, vmId),
                new(arrival, TokenArmingRules.RelocateIn, null, guest.Guest.Name)
            ];
            return await gate.RunArmedAsync(gestures, async () => InfraMcpRules.Job(string.Format(C, Messages.Mcp_What_Relocate, guest.DisplayName, to.Name),
                await relocations.StartAsync(new RelocateRequest
                {
                    Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId, Name = guest.Guest.Name }], DestinationId = to.Id, Node = node?.Trim(), Storage = storage?.Trim()
                }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_guest", Title = "Delete a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a stopped VM or container with its disks (its backups are kept). Cannot be undone: ask the user to type the VM name " +
                 "and pass it as confirmName." + Arming)]
    [McpMirror(typeof(BulkGuestsController), nameof(BulkGuestsController.DeleteAsync))]
    public Task<string> DeleteGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            Confirm(guest, confirmName);
            var targets = guests.CheckBulkTargets([new GuestTarget { DatacenterId = dc.Id, VmId = vmId, Name = guest.Guest.Name }]);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, TokenArmingRules.Delete, vmId)], async () =>
                InfraMcpRules.Job(Format(Messages.Mcp_What_Delete, guest), await deletes.DeleteAsync(new GuestDeleteRequest
                {
                    Targets = targets, Confirm = confirmName.Trim()
                }, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ paquets

    [McpServerTool(Name = "update_guest_packages", Title = "Update the packages of a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Update packages in a running VM or CT (apt, dnf, Windows Update): a job, snapshot first. Mode all, security or package (Linux). Reboot only if reboot is true. Never a major version." + Arming)]
    [McpMirror(typeof(GuestPackagesController), nameof(GuestPackagesController.StartAsync))]
    public Task<string> UpdateGuestPackagesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("'all', 'security' or 'package'.")] [AllowedValues("all", "security", "package")] string mode = "all",
        [Description("Mode 'package': the package names (the package and those of the same source, e.g. openssl, libssl1.1).")] [MaxLength(NodeSshRules.PackagesMax)]
        string[]? packageNames = null,
        [Description("Take a snapshot first (kept, to delete by hand once the VM is checked).")] bool snapshot = true,
        [Description("Reboot the VM at the end if the update needs it.")] bool reboot = false,
        [Description("Windows: also update the programs with winget, when it is in the VM.")] bool winget = false,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, Tool());
            await gate.CheckAsync(Mirror(), new McpTarget(dc.Id, vmId), Tool(), true, ct);
            // Snapshot before, restart at the end: their rights on the VM too, like the API action (StartAsync checks them VM by VM).
            if (snapshot)
                await gate.CheckAsync(new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.CreateSnapshotAsync)), new McpTarget(dc.Id, vmId),
                    Tool(), false, ct);
            if (reboot)
                await gate.CheckAsync(new McpMirrorAttribute(typeof(GuestsController), nameof(GuestsController.PowerAsync)), new McpTarget(dc.Id, vmId),
                    Tool(), false, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            var chosen = mode switch { "security" => PackageUpdateMode.Security, "package" => PackageUpdateMode.Package, _ => PackageUpdateMode.All };
            var names = chosen == PackageUpdateMode.Package ? (packageNames ?? []).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0).ToList() : [];
            List<McpGesture> gestures = [new(guest.Datacenter, TokenArmingRules.Packages, vmId)];
            if (snapshot)
                gestures.Add(new McpGesture(guest.Datacenter, TokenArmingRules.Snapshot, vmId));
            if (reboot)
                gestures.Add(new McpGesture(guest.Datacenter, TokenArmingRules.Reboot, vmId));
            return await gate.RunArmedAsync(gestures, async () =>
                InfraMcpRules.Job(Format(Messages.Mcp_What_Packages, guest), await packages.StartAsync(new GuestPackagesRequest
                {
                    Targets = [new GuestTarget { DatacenterId = dc.Id, VmId = vmId, Name = guest.Guest.Name }], Mode = chosen, Packages = names, Package = names.FirstOrDefault(),
                    Snapshot = snapshot, Reboot = reboot, Winget = winget
                }, gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ commun

    private Task<string> PowerAsync(string datacenter, int vmId, PowerAction action, string gesture, string what, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        GuestGestureAsync(datacenter, vmId, gesture, (guest, user) =>
            locks.RunAsync(guest.Datacenter.Id, vmId, user, AuditActions.FromPower(action), token => guests.PowerAsync(guest.Datacenter.Id, vmId, action, user, token),
                false, ct), guest => Format(what, guest), ct, method: method);

    /// <summary>
    ///     Action on a VM: checks of the mirrored action on this VM, VM re-read, arming (or the link to click), then the service; the
    ///     result gives the Proxmox task and the number of the operation.
    /// </summary>
    private Task<string> GuestGestureAsync(string datacenter, int vmId, string gesture, Func<GuestContext, AppUser, Task<OperationResult>> act,
        Func<GuestContext, string> what, CancellationToken ct, bool armFirst = true, string? target = null, string? confirm = null,
        string? note = null, string? invalid = null, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct, McpMirrors.ToolName(GetType(), method));
            await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(dc.Id, vmId), McpMirrors.ToolName(GetType(), method), true, ct);
            var guest = await gate.GuestAsync(dc.Id, vmId, ct);
            // Retyped name checked before anything: an unconfirmed action does not even ask for arming.
            if (confirm is not null)
                Confirm(guest, confirm);
            // Refused value (rights and datacenter already checked and audited): refusal before arming, no arming for nothing.
            if (invalid is not null)
                throw ApiException.Validation(invalid);
            return await gate.RunArmedAsync([new McpGesture(guest.Datacenter, gesture, vmId, null, target)],
                async () => InfraMcpRules.Operation(what(guest), await act(guest, gate.User)) + (note is null ? "" : " " + note), ct, armFirst);
        });

    /// <summary>Name retyped by the person: refusal without doing anything if it is neither that of the VM nor its number (same rule as on screen).</summary>
    private static void Confirm(GuestContext guest, string? typed)
    {
        if (!InfraMcpRules.Confirms(guest.Guest.Name, guest.Guest.VmId, typed))
            throw McpCalls.NotConfirmed(Messages.Error_Mcp_NotConfirmed);
    }

    private static string Format(string format, GuestContext guest) => string.Format(C, format, guest.DisplayName);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
