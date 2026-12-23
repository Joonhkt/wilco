using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: container, device, firewall, disks, HA, lock and relocations of a VM". Each tool
///     mirrors an action of GuestsController or RelocationsController (<see cref="McpMirrorAttribute" />), its body checks
///     (additional rights on the VM, storages), its arming, and calls the same service. A job returns its identifier, to follow with wait_job.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrVm2McpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    IGuestLockWaiter locks,
    IRelocationService relocations,
    IInventoryService inventory,
    IResourceScope resources,
    ILogger<EcrVm2McpTools> logger) : EcrVmMcpBase(gate, locks, logger)
{
    private const string Moves = "Disks to move, each written disk=storage (e.g. scsi1=ceph; see get_guest_disk_storages).";
    private const string Pos = "Rule position, from 0 (see get_guest_firewall).";
    private const string Digest = "Digest read with the rules (get_guest_firewall): refused if they changed since. Omit to skip the check.";
    private const string RelocationId = "Relocation id (see get_relocation_kept).";

    private readonly IGuestLockWaiter _Locks = locks;

    // ------------------------------------------------------------------ container and device

    [McpServerTool(Name = "add_guest_mount_point", Title = "Add a mount point", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a mount point to a container: a new volume of a storage, mounted at a path of the container (never a host folder)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddMountPointAsync))]
    public Task<string> AddGuestMountPointAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Storage of the node (see get_guest_disk_storages).")] [Required] [MaxLength(64)] string storage,
        [Description("Size in GiB.")] [Range(1, 65_536)] int sizeGb,
        [Description("Path in the container, e.g. /data.")] [Required] [MaxLength(255)] string path,
        [Description("Included in backups.")] bool backup = true,
        [Description("Read only.")] bool readOnly = false,
        [Description("ACL support.")] bool acl = false,
        [Description("User quotas (privileged container).")] bool quota = false, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.MountPoint, AuditActions.MountPointAdd,
            (guest, user, token) => guests.AddMountPointAsync(guest.Datacenter.Id, vmId, new AddMountPointRequest
            {
                Storage = storage.Trim(), SizeGb = sizeGb, Path = path.Trim(), Backup = backup, ReadOnly = readOnly, Acl = acl, Quota = quota
            }, user, token), guest => Format(Messages.Mcp_EcrVm_MountPoint, guest, path.Trim()), ct,
            before: guest => resources.EnsureStorageAsync(Capabilities.VmConfig, guest.Datacenter.Id, storage.Trim(), ct));

    [McpServerTool(Name = "convert_guest_container", Title = "Convert a container", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Convert a container between privileged and unprivileged: a job (backup, restore under a new VMID, names swapped). Ask " +
                 "the user to type its name as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.ConvertContainerAsync))]
    public Task<string> ConvertGuestContainerAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Backup storage of the node for the copy (see list_guest_backups).")] [Required] [MaxLength(64)] string backupStorage,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        [Description("Shut the container down first if it runs.")] bool stopFirst = false, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.ContainerConvert, AuditActions.ContainerConvert,
            (guest, user, token) => guests.ConvertContainerAsync(guest.Datacenter.Id, vmId, new ConvertContainerRequest
            {
                ConfirmName = confirmName.Trim(), BackupStorage = backupStorage.Trim(), StopFirst = stopFirst
            }, user, token), guest => Format(Messages.Mcp_EcrVm_ContainerConvert, guest), ct, before: async guest =>
            {
                await Confirm(guest, confirmName);
                await resources.EnsureStorageAsync(Capabilities.VmBackups, guest.Datacenter.Id, backupStorage.Trim(), ct);
            });

    [McpServerTool(Name = "add_guest_device", Title = "Pass a PCI or USB device", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Pass a PCI or USB device to a VM through a device mapping of the datacenter (see get_node_device_mappings); refused under HA, " +
                 "applied at the next start." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddDeviceAsync))]
    public Task<string> AddGuestDeviceAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("pci or usb.")] [AllowedValues("pci", "usb")] string type,
        [Description("Mapping name.")] [Required] [MaxLength(128)] string mapping,
        [Description("PCI only: as PCI Express (q35 machine).")] bool pcie = false, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Device, AuditActions.GuestDeviceAdd,
            (guest, user, token) => guests.AddDeviceAsync(guest.Datacenter.Id, vmId, new GuestDeviceAddRequest { Type = type, Mapping = mapping.Trim(), Pcie = pcie },
                user, token), guest => Format(Messages.Mcp_EcrVm_Device, guest, mapping.Trim()), ct,
            before: guest => resources.EnsureMappingAsync(Capabilities.VmConfig, guest.Datacenter.Id, vmId, mapping.Trim(), ct));

    [McpServerTool(Name = "set_guest_user_password", Title = "Change a password in a VM", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change the password of an account inside a running VM through the QEMU guest agent. The password is never logged, never " +
                 "returned; only the account is audited." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetUserPasswordAsync))]
    public Task<string> SetGuestUserPasswordAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Account name in the VM.")] [Required] [MaxLength(64)] string username,
        [Description("New password. Never logged, never returned.")] [Required] [MaxLength(256)] string password, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, TokenArmingRules.UserPassword, vmId)], async guest =>
            InfraMcpRules.Operation(Format(Messages.Mcp_EcrVm_UserPassword, guest, username.Trim()), await guests.SetUserPasswordAsync(guest.Datacenter.Id, vmId,
                new GuestPasswordRequest { Username = username.Trim(), Password = password }, Gate.User, ct)), ct);

    // ------------------------------------------------------------------ pare-feu

    [McpServerTool(Name = "set_guest_firewall", Title = "Turn the VM firewall on or off", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Turn the Proxmox firewall of a VM or container on or off (its rules kept). On with policy DROP and no rule cuts what comes in." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetFirewallAsync))]
    public Task<string> SetGuestFirewallAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("true: on; false: off.")] bool enabled, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Firewall, AuditActions.Firewall,
            (guest, user, token) => guests.SetFirewallAsync(guest.Datacenter.Id, vmId, enabled, user, token), guest => Format(Messages.Mcp_EcrVm_Firewall, guest), ct);

    [McpServerTool(Name = "set_guest_firewall_options", Title = "Set the VM firewall options", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Firewall options of a VM or container: on/off, in and out policies, MAC and IP filters, log levels. Each value omitted keeps " +
                 "the current one (see get_guest_firewall)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetFirewallOptionsAsync))]
    public Task<string> SetGuestFirewallOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Firewall on.")] bool? enabled = null,
        [Description("Policy in.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyIn = null,
        [Description("Policy out.")] [AllowedValues("ACCEPT", "DROP", "REJECT")] string? policyOut = null,
        [Description("MAC filter.")] bool? macFilter = null,
        [Description("IP filter.")] bool? ipFilter = null,
        [Description("Log level in: nolog, emerg, alert, crit, err, warning, notice, info, debug.")] [MaxLength(8)] string? logLevelIn = null,
        [Description("Log level out (same values).")] [MaxLength(8)] string? logLevelOut = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Firewall, AuditActions.Firewall, async (guest, user, token) =>
                await guests.SetFirewallOptionsAsync(guest.Datacenter.Id, vmId, InfraMcpRules.FirewallOptionsEdit(await guests.GetFirewallAsync(guest.Datacenter.Id, vmId, token),
                    enabled, policyIn, policyOut, macFilter, ipFilter, logLevelIn, logLevelOut), user, token),
            guest => Format(Messages.Mcp_EcrVm_Firewall, guest), ct);

    [McpServerTool(Name = "add_guest_firewall_rule", Title = "Add a VM firewall rule", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a firewall rule to a VM or container: direction, action, macro or protocol and ports, source, destination, interface, " +
                 "comment; at the top unless moveTo is given." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddFirewallRuleAsync))]
    public Task<string> AddGuestFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("in, out or group.")] [AllowedValues("in", "out", "group")] string type = "in",
        [Description("ACCEPT, DROP, REJECT, or a security group name (type group).")] [MaxLength(64)] string action = "ACCEPT",
        [Description("Rule enabled.")] bool enabled = true,
        [Description("Macro, e.g. SSH, HTTPS.")] [MaxLength(64)] string? macro = null,
        [Description("Source: IP, CIDR, alias or +ipset.")] [MaxLength(512)] string? source = null,
        [Description("Destination: IP, CIDR, alias or +ipset.")] [MaxLength(512)] string? dest = null,
        [Description("Protocol: tcp, udp, icmp...")] [MaxLength(16)] string? proto = null,
        [Description("Destination port(s), e.g. 22 or 8000:8100.")] [MaxLength(128)] string? dport = null,
        [Description("Interface: net0, net1...")] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description("Position to move the new rule to (0: top).")] [Range(0, 9999)] int? moveTo = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Firewall, AuditActions.Firewall,
            (guest, user, token) => guests.AddFirewallRuleAsync(guest.Datacenter.Id, vmId, new FirewallRuleRequest
            {
                Type = type, Action = action.Trim(), Enabled = enabled, Macro = TextRules.NullIfBlank(macro), Source = TextRules.NullIfBlank(source),
                Dest = TextRules.NullIfBlank(dest), Proto = TextRules.NullIfBlank(proto), Dport = TextRules.NullIfBlank(dport), Iface = TextRules.NullIfBlank(iface),
                Comment = TextRules.NullIfBlank(comment), MoveTo = moveTo
            }, user, token), guest => Format(Messages.Mcp_EcrVm_Firewall, guest), ct);

    [McpServerTool(Name = "update_guest_firewall_rule", Title = "Change a VM firewall rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change a firewall rule of a VM or container, designated by its position. Each value omitted keeps the current one, an empty " +
                 "text removes it; moveTo moves the rule." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateFirewallRuleAsync))]
    public Task<string> UpdateGuestFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Pos)] [Range(0, 9999)] int pos,
        [Description("in, out or group.")] [AllowedValues("in", "out", "group")] string? type = null,
        [Description("ACCEPT, DROP, REJECT, or a security group name (type group).")] [MaxLength(64)] string? action = null,
        [Description("Rule enabled.")] bool? enabled = null,
        [Description("Macro, e.g. SSH, HTTPS.")] [MaxLength(64)] string? macro = null,
        [Description("Source: IP, CIDR, alias or +ipset.")] [MaxLength(512)] string? source = null,
        [Description("Destination: IP, CIDR, alias or +ipset.")] [MaxLength(512)] string? dest = null,
        [Description("Protocol: tcp, udp, icmp...")] [MaxLength(16)] string? proto = null,
        [Description("Destination port(s).")] [MaxLength(128)] string? dport = null,
        [Description("Interface: net0, net1...")] [MaxLength(16)] string? iface = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null,
        [Description("New position (0: top).")] [Range(0, 9999)] int? moveTo = null,
        [Description(Digest)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Firewall, AuditActions.Firewall, async (guest, user, token) =>
            {
                var current = (await guests.GetFirewallAsync(guest.Datacenter.Id, vmId, token)).Rules.FirstOrDefault(r => r.Pos == pos)
                              ?? throw ApiException.NotFound(string.Format(C, Messages.Mcp_EcrVm_FirewallRule, guest.DisplayName, pos));
                return await guests.UpdateFirewallRuleAsync(guest.Datacenter.Id, vmId, pos,
                    InfraMcpRules.FirewallRuleEdit(current, type, action, enabled, macro, source, dest, proto, dport, iface, comment, moveTo, digest), user, token);
            },
            guest => Format(Messages.Mcp_EcrVm_FirewallRule, guest, pos.ToString(C)), ct);

    [McpServerTool(Name = "delete_guest_firewall_rule", Title = "Delete a VM firewall rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the firewall rule at this position of a VM or container; the others keep their order. Ask the user to type the VM name " +
                 "and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.DeleteFirewallRuleAsync))]
    public Task<string> DeleteGuestFirewallRuleAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Pos)] [Range(0, 9999)] int pos,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        [Description(Digest)] [MaxLength(64)] string? digest = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Firewall, AuditActions.Firewall,
            (guest, user, token) => guests.DeleteFirewallRuleAsync(guest.Datacenter.Id, vmId, pos, TextRules.NullIfBlank(digest), user, token),
            guest => Format(Messages.Mcp_EcrVm_FirewallRule, guest, pos.ToString(C)), ct, before: guest => Confirm(guest, confirmName));

    // ------------------------------------------------------------------ disks and migration

    [McpServerTool(Name = "migrate_guest_and_move_disks", Title = "Migrate a VM and move its disks", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Migrate a VM to another node, then move some of its disks to other storages: a job. Snapshots named in deleteSnapshots are " +
                 "deleted first (needs that right)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.MigrateAndMoveDisksAsync))]
    public Task<string> MigrateGuestAndMoveDisksAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Target node name (see get_guest_migration_plan).")] [Required] [MaxLength(64)] string targetNode,
        [Description(Moves)] [Required] [MinLength(1)] [MaxLength(32)] string[] moves,
        [Description("Live migration if running (default true).")] bool online = true,
        [Description("Also copy local disks.")] bool withLocalDisks = false,
        [Description("Target storage for local disks. Omit for the default.")] [MaxLength(64)] string? targetStorage = null,
        [Description("Snapshots to delete first (they block the migration).")] [MaxLength(64)] string[]? deleteSnapshots = null,
        [Description("Ignore the RAM reserve of the target node.")] bool overrideReserve = false, CancellationToken ct = default)
    {
        var (items, wrong) = InfraMcpRules.DiskMoves(moves);
        var snapshots = (deleteSnapshots ?? []).Select(s => s?.Trim() ?? "").Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var node = targetNode.Trim();
        return OnGuestAsync(datacenter, vmId, guest =>
            [
                new McpGesture(guest.Datacenter, TokenArmingRules.Migrate, vmId, null, node), new McpGesture(guest.Datacenter, TokenArmingRules.MoveDisk, vmId),
                .. (snapshots.Count > 0 ? new[] { new McpGesture(guest.Datacenter, TokenArmingRules.SnapshotDelete, vmId) } : Array.Empty<McpGesture>())
            ], async guest => InfraMcpRules.EcrJob(Format(Messages.Mcp_EcrVm_MigrateMove, guest, node), await guests.MigrateAndMoveDisksAsync(guest.Datacenter.Id, vmId,
                new MigrateRequest
                {
                    TargetNode = node, Online = online, WithLocalDisks = withLocalDisks, TargetStorage = TextRules.NullIfBlank(targetStorage), DeleteSnapshots = snapshots,
                    MovesAfter = items, OverrideReserve = overrideReserve, Reserve = MigrationStorageRules.UserReserve(overrideReserve)
                }, Gate.User, ct)), ct,
            before: async guest =>
            {
                // Like the action: the right to move a disk on the VM, and that to delete a snapshot if there are any to delete.
                await AlsoAsync(nameof(GuestsController.MoveDiskAsync), guest, ct);
                // Destination storages of the disks: those of its object groups, like the action.
                foreach (var target in items.Select(i => i.TargetStorage).Append(targetStorage ?? "").Where(t => !string.IsNullOrWhiteSpace(t))
                             .Select(t => t.Trim()).Distinct(StringComparer.Ordinal))
                    await resources.EnsureStorageAsync(Capabilities.VmDisks, guest.Datacenter.Id, target, ct);
                if (snapshots.Count > 0)
                    await AlsoAsync(nameof(GuestsController.DeleteSnapshotAsync), guest, ct);
            }, refusal: wrong is null ? null : string.Format(C, Messages.Error_Mcp_EcrVm_MoveWrong, wrong));
    }

    [McpServerTool(Name = "move_guest_disk", Title = "Move a disk", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Move one disk of a VM or container to another storage (live for a VM), the source deleted unless told otherwise. Returns the " +
                 "Proxmox task." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.MoveDiskAsync))]
    public Task<string> MoveGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Disk key (scsi0, rootfs, mp0...).")] [Required] [MaxLength(16)] string disk,
        [Description("Target storage (see get_guest_disk_storages).")] [Required] [MaxLength(64)] string targetStorage,
        [Description("Delete the source volume once copied (default true).")] bool deleteSource = true, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.MoveDisk, AuditActions.MoveDisk,
            (guest, user, token) => guests.MoveDiskAsync(guest.Datacenter.Id, vmId, new MoveDiskRequest
            {
                Disk = disk.Trim(), TargetStorage = targetStorage.Trim(), DeleteSource = deleteSource
            }, user, token), guest => Format(Messages.Mcp_EcrVm_MoveDisk, guest, disk.Trim()), ct,
            before: guest => resources.EnsureStorageAsync(Capabilities.VmDisks, guest.Datacenter.Id, targetStorage.Trim(), ct));

    [McpServerTool(Name = "move_guest_disks", Title = "Move several disks", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Move several disks of a VM or container to other storages: a job, one disk at a time; optionally stop and restart it, or " +
                 "delete its snapshots first (confirmName)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.MoveDisksAsync))]
    public Task<string> MoveGuestDisksAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Moves)] [Required] [MinLength(1)] [MaxLength(32)] string[] moves,
        [Description("Delete the source volumes once copied (default true).")] bool deleteSource = true,
        [Description("Shut the VM down before and start it after.")] bool stopAndRestart = false,
        [Description("Delete its snapshots first (they block a move).")] bool deleteSnapshots = false,
        [Description("With deleteSnapshots: " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default)
    {
        var (items, wrong) = InfraMcpRules.DiskMoves(moves);
        return OnGuestAsync(datacenter, vmId, guest =>
            [
                new McpGesture(guest.Datacenter, TokenArmingRules.MoveDisk, vmId),
                .. (deleteSnapshots ? new[] { new McpGesture(guest.Datacenter, TokenArmingRules.SnapshotDelete, vmId) } : Array.Empty<McpGesture>()),
                .. (stopAndRestart
                    ? new[] { new McpGesture(guest.Datacenter, TokenArmingRules.Shutdown, vmId), new McpGesture(guest.Datacenter, TokenArmingRules.Start, vmId) }
                    : Array.Empty<McpGesture>())
            ], async guest => InfraMcpRules.EcrJob(Format(Messages.Mcp_EcrVm_MoveDisks, guest), await guests.MoveDisksAsync(guest.Datacenter.Id, vmId, new MoveDisksRequest
            {
                Moves = items, DeleteSource = deleteSource, StopAndRestart = stopAndRestart, DeleteSnapshots = deleteSnapshots, ConfirmName = confirmName?.Trim() ?? ""
            }, Gate.User, ct)), ct,
            before: async guest =>
            {
                // Like the action: snapshots deleted → the right to delete a snapshot (and the retyped name); each target storage within the scope.
                if (deleteSnapshots)
                {
                    await Confirm(guest, confirmName);
                    await AlsoAsync(nameof(GuestsController.DeleteSnapshotAsync), guest, ct);
                }

                foreach (var target in items.Select(m => m.TargetStorage).Distinct(StringComparer.Ordinal))
                    await resources.EnsureStorageAsync(Capabilities.VmDisks, guest.Datacenter.Id, target, ct);
            }, refusal: wrong is null ? null : string.Format(C, Messages.Error_Mcp_EcrVm_MoveWrong, wrong));
    }

    // ------------------------------------------------------------------ HA and lock

    [McpServerTool(Name = "set_guest_ha", Title = "Put a VM under HA", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Put a VM or container under HA, or change its HA: requested state, group or rule, restarts and relocations, comment " +
                 "(see get_guest_ha_groups)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetHaAsync))]
    public Task<string> SetGuestHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("started (default), stopped, ignored or disabled.")] [AllowedValues("started", "stopped", "ignored", "disabled")] string state = "started",
        [Description("HA group (Proxmox 8). Omit for none.")] [MaxLength(64)] string? group = null,
        [Description("Restarts on the same node before relocating.")] [Range(0, 10)] int? maxRestart = null,
        [Description("Relocations to another node.")] [Range(0, 10)] int? maxRelocate = null,
        [Description("Comment.")] [MaxLength(256)] string? comment = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Ha, AuditActions.HaAdd,
            (guest, user, token) => guests.SetHaAsync(guest.Datacenter.Id, vmId, new HaRequest
            {
                State = Enum.Parse<HaRequestedState>(state, true), Group = TextRules.NullIfBlank(group), MaxRestart = maxRestart, MaxRelocate = maxRelocate,
                Comment = TextRules.NullIfBlank(comment)
            }, user, token), guest => Format(Messages.Mcp_EcrVm_Ha, guest), ct);

    [McpServerTool(Name = "remove_guest_ha", Title = "Remove a VM from HA", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a VM or container from HA (it is no longer restarted elsewhere if its node fails). Ask the user to type the VM name " +
                 "and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RemoveHaAsync))]
    public Task<string> RemoveGuestHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.HaRemove, AuditActions.HaRemove,
            (guest, user, token) => guests.RemoveHaAsync(guest.Datacenter.Id, vmId, user, token), guest => Format(Messages.Mcp_EcrVm_Ha, guest), ct,
            before: guest => Confirm(guest, confirmName));

    [McpServerTool(Name = "repair_guest_ha", Title = "Repair the HA of a VM", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Repair an HA service in error: removed then put back with the same options; the VM is not stopped." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RepairHaAsync))]
    public Task<string> RepairGuestHaAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.HaRepair, AuditActions.HaUpdate,
            (guest, user, token) => guests.RepairHaAsync(guest.Datacenter.Id, vmId, user, token), guest => Format(Messages.Mcp_EcrVm_Ha, guest), ct);

    [McpServerTool(Name = "unlock_guest", Title = "Unlock a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Remove a lock left on a VM or container (backup, migration... that ended badly; see get_guest_lock)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UnlockAsync))]
    public Task<string> UnlockGuestAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId, CancellationToken ct = default) =>
        OnGuestAsync(datacenter, vmId, guest => [new McpGesture(guest.Datacenter, TokenArmingRules.Unlock, vmId)], async guest =>
            InfraMcpRules.Operation(Format(Messages.Mcp_EcrVm_Unlock, guest), await _Locks.UnlockAsync(guest.Datacenter.Id, vmId, Gate.User, ct)), ct);

    // ------------------------------------------------------------------ relocations

    [McpServerTool(Name = "answer_relocation", Title = "Answer a relocation step", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Answer a relocation step stopped on an error (see get_job): resume it, or leave that VM at its source." + Arming +
                 " Both datacenters may need it.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.AnswerAsync))]
    public Task<string> AnswerRelocationAsync([Description("Job id of the relocation.")] [Required] [MaxLength(64)] string jobId,
        [Description("Step index (see get_job).")] [Range(0, 10_000)] int stepIndex,
        [Description("true: resume; false: leave the VM at its source.")] bool resume, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var rows = await relocations.ByJobAsync(jobId.Trim(), Gate.User, ct);
            if (rows.Count == 0)
                throw await Gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, Messages.Jobs_NotFound);
            var source = await Gate.DatacenterAsync(rows[0].SourceId, ct, Tool());
            await Gate.CheckAsync(Mirror(), new McpTarget(source.Id), Tool(), true, ct);
            var gestures = await RelocationGesturesAsync(rows, ct);
            return await Gate.RunArmedAsync(gestures, async () => InfraMcpRules.EcrJob(string.Format(C, Messages.Mcp_EcrVm_RelocationAnswer, InfraMcpRules.RelocationNames(rows)),
                await relocations.AnswerAsync(jobId.Trim(), stepIndex, resume, Gate.User, ct)), ct);
        });

    [McpServerTool(Name = "keep_relocation", Title = "Keep a relocated original longer", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Keep the stopped original of a relocated VM 7 more days, like 'Keep 7 more days' of the reminder. Nothing is written to Proxmox.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.KeepAsync))]
    public Task<string> KeepRelocationAsync([Description(RelocationId)] [Range(1, long.MaxValue)] long relocationId, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var row = await KeptAsync(relocationId, ct);
            await Gate.CheckAsync(Mirror(), new McpTarget(row.KeptDatacenterId), Tool(), true, ct);
            return InfraMcpRules.KeptLines(await relocations.KeepAsync([relocationId], Gate.User, ct));
        });

    [McpServerTool(Name = "delete_relocation_kept", Title = "Delete a relocated original", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete the stopped original kept after a relocation, disks included (the copy runs at the destination): a job. Ask the " +
                 "user to type the VM name as confirmName." + Arming)]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.DeleteKeptAsync))]
    public Task<string> DeleteRelocationKeptAsync([Description(RelocationId)] [Range(1, long.MaxValue)] long relocationId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var row = await KeptAsync(relocationId, ct);
            var kept = await Gate.DatacenterAsync(row.KeptDatacenterId, ct, Tool());
            await Gate.CheckAsync(Mirror(), new McpTarget(kept.Id), Tool(), true, ct);
            if (!InfraMcpRules.Confirms(row.Name, row.KeptVmId, confirmName))
                throw McpCalls.NotConfirmed(Messages.Error_Mcp_NotConfirmed);
            var record = await inventory.GetDatacenterAsync(kept.Id, ct);
            return await Gate.RunArmedAsync([new McpGesture(record, TokenArmingRules.Delete, row.KeptVmId)], async () =>
                InfraMcpRules.EcrJob(string.Format(C, Messages.Mcp_EcrVm_RelocationDelete, row.Name, kept.Name),
                    await relocations.DeleteKeptAsync([relocationId], Gate.User, ct)), ct);
        });

    [McpServerTool(Name = "return_relocation", Title = "Go back to the relocated original", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Go back to the original of a relocated VM: the copy is shut down at the destination, the original started again at the " +
                 "source: a job." + Arming + " Both datacenters may need it.")]
    [McpMirror(typeof(RelocationsController), nameof(RelocationsController.ReturnAsync))]
    public Task<string> ReturnRelocationAsync([Description(RelocationId)] [Range(1, long.MaxValue)] long relocationId, CancellationToken ct = default) =>
        McpCalls.RunAsync(Logger, async () =>
        {
            var row = await KeptAsync(relocationId, ct);
            var source = await Gate.DatacenterAsync(row.SourceId, ct, Tool());
            var destination = await Gate.DatacenterAsync(row.DestinationId, ct, Tool());
            await Gate.CheckAsync(Mirror(), new McpTarget(source.Id), Tool(), true, ct);
            McpGesture[] gestures =
            [
                new(await inventory.GetDatacenterAsync(destination.Id, ct), TokenArmingRules.Stop, row.TargetVmId),
                new(await inventory.GetDatacenterAsync(source.Id, ct), TokenArmingRules.Start, row.VmId)
            ];
            return await Gate.RunArmedAsync(gestures, async () => InfraMcpRules.EcrJob(string.Format(C, Messages.Mcp_EcrVm_RelocationReturn, row.Name, source.Name),
                await relocations.ReturnAsync([relocationId], Gate.User, ct)), ct);
        });

    // ------------------------------------------------------------------ commun

    /// <summary>Additional right required on the VM by an option of the action, like the action's <c>EnsureOnGuestAsync</c>:
    /// the mirrored action that carries it.</summary>
    private Task AlsoAsync(string action, GuestContext guest, CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string method = "") =>
        Gate.CheckAsync(new McpMirrorAttribute(typeof(GuestsController), action), new McpTarget(guest.Datacenter.Id, guest.Guest.VmId),
            McpMirrors.ToolName(GetType(), method), false, ct);

    /// <summary>Kept VM of this relocation, among those the person sees; otherwise the refusal that refers to get_relocation_kept.</summary>
    /// <summary>Kept original of a relocation; unknown: refusal traced (<see cref="InfraMcpGate.RefusedAsync" />).</summary>
    private async Task<RelocationDto> KeptAsync(long id, CancellationToken ct, [System.Runtime.CompilerServices.CallerMemberName] string method = "") =>
        (await relocations.KeptAsync(ct)).FirstOrDefault(r => r.Id == id)
        ?? throw await Gate.RefusedAsync(McpMirrors.ToolName(GetType(), method), StatusCodes.Status404NotFound,
            string.Format(C, Messages.Error_Mcp_EcrVm_RelocationUnknown, id));

    /// <summary>Actions of a relocation in progress: move each VM at the source, receive it (by its name) at the destination, like relocate_guest.</summary>
    private async Task<IReadOnlyList<McpGesture>> RelocationGesturesAsync(IReadOnlyList<RelocationDto> rows, CancellationToken ct)
    {
        var gestures = new List<McpGesture>();
        foreach (var row in rows)
        {
            gestures.Add(new McpGesture(await inventory.GetDatacenterAsync(row.SourceId, ct), TokenArmingRules.Relocate, row.VmId));
            gestures.Add(new McpGesture(await inventory.GetDatacenterAsync(row.DestinationId, ct), TokenArmingRules.RelocateIn, null, row.Name));
        }

        return gestures;
    }

    private McpMirrorAttribute Mirror([System.Runtime.CompilerServices.CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([System.Runtime.CompilerServices.CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
