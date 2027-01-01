using Entities.Settings;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     VM page. Addresses: those of the QEMU agent (or of the container interfaces) if <paramref name="liveAddresses" />, otherwise those
    ///     of the configuration (the page reads the others separately, <see cref="GetAddressesAsync" />).
    /// </summary>
    Task<GuestDetailDto> GetDetailAsync(string datacenterId, int vmId, bool liveAddresses, CancellationToken ct);

    /// <summary>IP addresses read by the QEMU agent (interfaces of a container); those of the configuration if they are unreadable.</summary>
    Task<IReadOnlyList<GuestIpAddress>> GetAddressesAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     VM page: the last known addresses served at once, read again in the background (the agent can take seconds to answer); only
    ///     the first opening waits for the reading. The caller's scope is checked at each call, before the kept value.
    /// </summary>
    Task<IReadOnlyList<GuestIpAddress>> GetKnownAddressesAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     File systems of a running VM, read by the guest agent (get-fsinfo): space actually used; empty for an LXC, a VM
    ///     stopped or without agent (wait bounded by the agent call setting).
    /// </summary>
    Task<IReadOnlyList<GuestFileSystemDto>> GetFileSystemsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Console: vncproxy or, in terminal mode, guest termproxy. Audited operation, exempt from arming (ArmingExemptions), then
    ///     single-use session for the WebSocket. Same audit, same arming exemption, same single-use session.
    /// </summary>
    Task<ConsoleTicketDto> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, AppUser user, CancellationToken ct, long? aiConversation = null);

    /// <summary>
    ///     Console of a VM opened from a client's page (Support): same opening, without arming, traced with the client (name and code in the
    ///     detail of the entry); the session keeps the client code, its rights are checked again against it as long as the console stays open.
    /// </summary>
    Task<ConsoleTicketDto> OpenClientConsoleAsync(string datacenterId, int vmId, ClientDto client, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<RrdPoint>> GetRrdAsync(string datacenterId, int vmId, string timeframe, CancellationToken ct);

    /// <summary>Instant counters per interface and per disk (status/current: nics, blockstat), nothing is recorded.</summary>
    Task<GuestLiveDto> GetLiveAsync(string datacenterId, int vmId, CancellationToken ct);
    Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, AppUser user, CancellationToken ct);

    /// <summary>"Shut down" with its timeout and forced stop; without choice (<paramref name="options" /> null), like the form without options.</summary>
    Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? options, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Like the form with options, rerun by "Retry" from the failed operation <paramref name="retryOf" />: noted in
    ///     the audit ("rerun from operation 26A-42"), an unreadable number is refused.
    /// </summary>
    Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? options, string? retryOf, AppUser user, CancellationToken ct);
    Task<BulkPowerResult> BulkPowerAsync(BulkPowerRequest request, AppUser user, CancellationToken ct);

    /// <summary>Bulk action of the inventory (VMs of one datacenter): one job, one step per VM, each audited like <see cref="PowerAsync(string, int, PowerAction, AppUser, CancellationToken)" />.</summary>
    Task<JobDto> BulkPowerJobAsync(BulkPowerRequest request, AppUser user, CancellationToken ct);

    /// <summary>Bulk HA of the inventory (VMs of one datacenter): one job, one step per VM (a VM already under HA is left as is).</summary>
    Task<JobDto> BulkHaJobAsync(BulkHaRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Snapshot of several VMs of a datacenter (inventory bulk bar, MCP tool): one job, one step per VM, each by
    ///     <see cref="CreateSnapshotAsync" /> (audit, action number, veto); name and description validated before anything.
    /// </summary>
    Task<JobDto> BulkSnapshotJobAsync(BulkSnapshotRequest request, AppUser user, CancellationToken ct);

    /// <summary>Bulk migration: each VM goes through <see cref="MigrateAsync" /> (plan, refusals, target RAM, audit).</summary>
    /// <summary>Bulk migration: one job (one step per VM, each checked and audited like a single migration).</summary>
    Task<JobDto> BulkMigrateAsync(BulkMigrateRequest request, AppUser user, CancellationToken ct);

    /// <summary>Plan of a bulk migration (VMs of one datacenter): targets, RAM after migration, verdicts VM by VM.</summary>
    Task<BulkMigrationPlanDto> GetBulkMigrationPlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct);

    /// <summary>Bulk backup: one vzdump task per VM, like <see cref="BackupAsync" />.</summary>
    Task<BulkPowerResult> BulkBackupAsync(BulkBackupRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Bulk HA: <see cref="RemoveHaAsync" />, requested state ignored / disabled of a VM already under HA, or putting under HA (VMs already
    ///     under HA left aside).
    /// </summary>
    Task<BulkPowerResult> BulkHaAsync(BulkHaRequest request, AppUser user, CancellationToken ct);
    Task<OperationResult> SetOnbootAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct);

    /// <summary>Sets or removes the Proxmox protection (<c>protection</c> of the config): neither deletion nor restore on top.</summary>
    Task<OperationResult> SetProtectionAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct);

    /// <summary>Protection set or removed on several VMs of a datacenter: one job, one step per VM, each as on the page.</summary>
    Task<JobDto> BulkProtectionJobAsync(BulkProtectionRequest request, AppUser user, CancellationToken ct);

    /// <summary>Enables the "agent" option of several VMs of a datacenter ("Guest agent" tool): one job, one step per VM.</summary>
    Task<JobDto> BulkAgentJobAsync(BulkAgentRequest request, AppUser user, CancellationToken ct);

    /// <summary>Among these VMs, those whose Proxmox protection is set (read only of their config, four at a time); an unreadable VM is not in it.</summary>
    Task<IReadOnlyList<GuestTarget>> GetProtectedAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct);

    /// <summary>
    ///     Configured resources: sockets, cores, RAM, bridge / VLAN of the cards (one config write), then disk
    ///     enlargement (one task per disk). Only what changes is sent.
    /// </summary>
    Task<OperationResult> UpdateConfigAsync(string datacenterId, int vmId, GuestConfigUpdateRequest request, AppUser user, CancellationToken ct);

    /// <summary>ISOs that the VM's node sees, for its CD drive (the VirtIO drivers first for a Windows VM).</summary>
    Task<IReadOnlyList<IsoFileDto>> GetIsoChoicesAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Inserts an ISO (first empty CD drive, otherwise a SCSI drive added live), or ejects the VM's CDs (<c>Iso</c> null).</summary>
    Task<OperationResult> SetCdromAsync(string datacenterId, int vmId, GuestCdromRequest request, AppUser user, CancellationToken ct);

    /// <summary>Choices of the "Clone" dialog: free number, online nodes (maintenance flagged) and their disk storages.</summary>
    Task<CloneOptionsDto> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Clones a VM or container (full, or linked from a template) to a node and a storage; audited.</summary>
    Task<OperationResult> CloneAsync(string datacenterId, int vmId, CloneRequest request, AppUser user, CancellationToken ct);

    /// <summary>Adds a new disk (VM only) on a storage of the node that has room, at the first free drive of its bus; audited.</summary>
    Task<OperationResult> AddDiskAsync(string datacenterId, int vmId, AddDiskRequest request, AppUser user, CancellationToken ct);
    Task<OperationResult> RemoveDiskAsync(string datacenterId, int vmId, RemoveDiskRequest request, AppUser user, CancellationToken ct);

    /// <summary>Existing disk modified (no. 93): cache, discard, SSD, IO thread, I/O mode, backup; the rest of its line is kept.</summary>
    Task<OperationResult> UpdateDiskAsync(string datacenterId, int vmId, UpdateDiskRequest request, AppUser user, CancellationToken ct);

    /// <summary>Disk detached without destroying anything (no. 94): its volume remains, as unusedN.</summary>
    Task<OperationResult> DetachDiskAsync(string datacenterId, int vmId, DetachDiskRequest request, AppUser user, CancellationToken ct);

    /// <summary>Unused volume reattached (no. 95) on a bus and a slot.</summary>
    Task<OperationResult> AttachDiskAsync(string datacenterId, int vmId, AttachDiskRequest request, AppUser user, CancellationToken ct);

    /// <summary>Boot order (no. 96): <c>boot: order=…</c>.</summary>
    Task<OperationResult> SetBootOrderAsync(string datacenterId, int vmId, BootOrderRequest request, AppUser user, CancellationToken ct);

    /// <summary>Cloud-init drive added (no. 98).</summary>
    Task<OperationResult> AddCloudInitDriveAsync(string datacenterId, int vmId, AddCloudInitDriveRequest request, AppUser user, CancellationToken ct);

    /// <summary>Adds a new network card (VM or container) at the first free netN number, on a bridge or VNet of the node; live; audited (no. 70).</summary>
    Task<OperationResult> AddNetworkAsync(string datacenterId, int vmId, AddNetworkRequest request, AppUser user, CancellationToken ct);

    /// <summary>Existing card modified: network, VLAN, model, MAC, rate, MTU, firewall; the rest of its line is kept.</summary>
    Task<OperationResult> UpdateNetworkAsync(string datacenterId, int vmId, string key, UpdateNetworkRequest request, AppUser user, CancellationToken ct);

    /// <summary>PCI or USB device passed through a mapping: refused under HA; applied at the next start.</summary>
    Task<OperationResult> AddDeviceAsync(string datacenterId, int vmId, GuestDeviceAddRequest request, AppUser user, CancellationToken ct);

    /// <summary>Existing card removed: the netN line deleted; <paramref name="shownMac" />: MAC of the card shown, refused if another one took the key.</summary>
    Task<OperationResult> RemoveNetworkAsync(string datacenterId, int vmId, string key, AppUser user, CancellationToken ct, string? shownMac = null);

    /// <summary>Changes the password of an account of the running VM through the QEMU agent; audited without the password.</summary>
    Task<OperationResult> SetUserPasswordAsync(string datacenterId, int vmId, GuestPasswordRequest request, AppUser user, CancellationToken ct);

    /// <summary>Enables / disables the QEMU agent, the other settings of the option kept; taken into account at the next start.</summary>
    Task<OperationResult> SetAgentAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct);
    Task<IReadOnlyList<SnapshotDto>> GetSnapshotsAsync(string datacenterId, int vmId, CancellationToken ct);
    Task<OperationResult> CreateSnapshotAsync(string datacenterId, int vmId, SnapshotCreateRequest request, AppUser user, CancellationToken ct);

    Task<OperationResult> RollbackSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotRollbackRequest request, AppUser user,
        CancellationToken ct);

    /// <summary>Deletes a snapshot; with <paramref name="created" /> (when the one shown was taken), refused if another one has its name since.</summary>
    Task<OperationResult> DeleteSnapshotAsync(string datacenterId, int vmId, string snapshot, string confirmName, AppUser user, CancellationToken ct,
        DateTimeOffset? created = null);

    /// <summary>Last snapshot of each ticked VM of a datacenter (read only): those that have one, those left aside.</summary>
    Task<BulkSnapshotLastPlanDto> PlanSnapshotLastAsync(IReadOnlyList<GuestTarget> targets, SnapshotLastAction action, CancellationToken ct);

    /// <summary>Roll back to the last snapshot of each ticked VM, and/or delete it: one job, one subtask per VM (input checked again).</summary>
    Task<JobDto> BulkSnapshotLastJobAsync(BulkSnapshotLastRequest request, AppUser user, CancellationToken ct);
    Task<GuestBackupsDto> GetBackupsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Same list without what is hidden from a limited person: for a step of wilco that looks for the backup it has just made, never for a page.</summary>
    Task<GuestBackupsDto> GetAllBackupsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Backup of a previous VM with the same number requested by a restricted person: 404 traced; otherwise nothing.</summary>
    Task EnsureBackupShownAsync(string datacenterId, int vmId, string? volId, CancellationToken ct);

    /// <summary>
    ///     Storage that another datacenter also writes to, or may write to (one of them unreadable): the backup must be proven to be that of this
    ///     VM (<see cref="BackupOriginRules" />), otherwise 409 refusal audited under <paramref name="action" />. Other storages: nothing checked.
    /// </summary>
    Task EnsureBackupOwnedAsync(string datacenterId, int vmId, string storage, string volId, string action, CancellationToken ct);

    /// <summary>Is this backup proven to be that of this VM, whoever else writes to its storage (<see cref="BackupOriginRules" />)?</summary>
    Task<bool> IsBackupProvenAsync(string datacenterId, int vmId, string volId, CancellationToken ct);

    /// <summary>Content of a backup of the VM (configuration: vCPU, RAM, disks, cards), read before restoring it.</summary>
    Task<BackupContentDto> GetBackupContentAsync(string datacenterId, int vmId, string volId, CancellationToken ct);

    /// <summary>Note and protection of a non-PBS backup of the VM; armed, audited.</summary>
    Task<OperationResult> UpdateBackupVolumeAsync(string datacenterId, int vmId, BackupVolumeRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes a non-PBS backup of the VM: VM name retyped, refused if protected; armed, audited.</summary>
    Task<OperationResult> DeleteBackupVolumeAsync(string datacenterId, int vmId, string volId, string? confirmName, AppUser user, CancellationToken ct);

    /// <summary>VM firewall: enabled or not, policies, rules.</summary>
    Task<GuestFirewallDto> GetFirewallAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Enables or disables the VM firewall (arming, audit).</summary>
    Task<OperationResult> SetFirewallAsync(string datacenterId, int vmId, bool enabled, AppUser user, CancellationToken ct);

    /// <summary>VM firewall options: enabled, policies, MAC and IP filters, log levels; armed, audited.</summary>
    Task<OperationResult> SetFirewallOptionsAsync(string datacenterId, int vmId, GuestFirewallOptionsRequest request, AppUser user, CancellationToken ct);

    /// <summary>Last lines of the VM firewall log (read).</summary>
    Task<IReadOnlyList<FirewallLogLineDto>> GetFirewallLogAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Adds a rule at the top of the VM firewall (validated here, arming, audit).</summary>
    Task<OperationResult> AddFirewallRuleAsync(string datacenterId, int vmId, FirewallRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>Modifies the rule at this position (validated here, read version checked, arming, audit), firewall enabled or not.</summary>
    Task<OperationResult> UpdateFirewallRuleAsync(string datacenterId, int vmId, int pos, FirewallRuleRequest request, AppUser user, CancellationToken ct);

    /// <summary>Deletes the rule at this position (read version checked, arming, audit).</summary>
    Task<OperationResult> DeleteFirewallRuleAsync(string datacenterId, int vmId, int pos, string? digest, AppUser user, CancellationToken ct);
    Task<OperationResult> BackupAsync(string datacenterId, int vmId, BackupRequest request, AppUser user, CancellationToken ct);

    /// <summary>Refuses before the VM is stopped for its backup: the storage holds its maximum of backups of this VM, Proxmox would refuse one more.</summary>
    Task EnsureBackupRoomAsync(string datacenterId, int vmId, string storage, AppUser user, CancellationToken ct);

    /// <summary>Restores a backup of the VM over itself (overwritten: stopped, name retyped), on its original storages or on another.</summary>
    Task<OperationResult> RestoreAsync(string datacenterId, int vmId, RestoreRequest request, AppUser user, CancellationToken ct);
    Task<MigrationPlanDto> GetMigrationPlanAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Nodes of the datacenter offered to a bulk migration (the controller checked the function on at least one of the ticked VMs): a
    ///     person who only sees a pool or VMs does not have the nodes in their overview.
    /// </summary>
    Task<IReadOnlyList<MigrationTargetNodeDto>> GetMigrationNodesAsync(string datacenterId, CancellationToken ct);

    /// <summary>Targets of a bulk action: at least one, at most the configured cap (400 otherwise).</summary>
    IReadOnlyList<GuestTarget> CheckBulkTargets(IReadOnlyList<GuestTarget> requested);

    /// <summary>
    ///     VMs of an action run in batches (bulk migration): no duplicate, at least one, no cap (the cap of bulk
    ///     actions sets the batch size).
    /// </summary>
    IReadOnlyList<GuestTarget> CheckLotTargets(IReadOnlyList<GuestTarget> requested);

    Task<OperationResult> MigrateAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Return of a VM to its node at the end of a maintenance (wizard, Reintegrate tool): same migration, but that node is not
    ///     refused for its maintenance (the maintenance is what brings its VMs back). Never exposed by a controller.
    /// </summary>
    Task<OperationResult> ReturnToNodeAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     The check of a migration alone, before a gesture that cannot be undone (deletion of the snapshots that block it): the refusals of the migration,
    ///     nothing launched.
    /// </summary>
    Task CheckMigrationAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct);

    Task<IReadOnlyList<StorageSummary>> GetDiskTargetStoragesAsync(string datacenterId, int vmId, CancellationToken ct);
    Task<OperationResult> MoveDiskAsync(string datacenterId, int vmId, MoveDiskRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Moves several disks: one job (one move per disk, one after the other, each audited like a single move); a
    ///     running container is stopped first then restarted at the end, even if a move fails.
    /// </summary>
    Task<JobDto> MoveDisksAsync(string datacenterId, int vmId, MoveDisksRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Migrates a VM then moves its chosen shared disks on the target (Proxmox only copies local disks): one job, the migration
    ///     first (precondition), then one move per disk, each audited like a single operation.
    /// </summary>
    Task<JobDto> MigrateAndMoveDisksAsync(string datacenterId, int vmId, MigrateRequest request, AppUser user, CancellationToken ct);
    Task<OperationResult> SetHaAsync(string datacenterId, int vmId, HaRequest request, AppUser user, CancellationToken ct);
    Task<OperationResult> RemoveHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>Removes the HA resource left by a deleted VM (page "VM deleted"); refused if the VM still exists; audited.</summary>
    Task<OperationResult> RemoveLeftoverHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>VM lock read at the source: estimated time of its release, or lock left behind and its cause; null if it is free (or a template).</summary>
    Task<GuestLockInfo?> GetLockAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Waits, in yellow on the job step, for the VM to be free (at most the configured duration); returns the time waited.</summary>
    Task<TimeSpan> WaitUnlockedAsync(string datacenterId, int vmId, JobStepContext context, CancellationToken ct);
    Task<IReadOnlyList<TaskDto>> GetGuestTasksAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Numbered operations of the VM (VM page › Operations), most recent first, at most the "interface.vm.operations" setting.</summary>
    Task<IReadOnlyList<AuditEntryDto>> GetGuestOperationsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Creation of the VM in Proxmox ("meta: ctime=" of its configuration); null if missing or unreadable (container, old VM).</summary>
    Task<DateTimeOffset?> GetCreatedAtAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Creation of the current VM of the number (log, tasks, "meta: ctime"), kept in memory (<see cref="Proxmox.GuestCreationCache" />).</summary>
    Task<GuestCreation> GetCreationAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>Confirmed VM (number, name and creation read again from Proxmox), to check again before a destructive action (<see
    /// cref="EnsureSameGuestAsync" />).</summary>
    Task<GuestIdentity> CaptureIdentityAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Right before a destructive action (first try as well as rerun): the VM of the number read again from Proxmox;
    ///     same VM: <see cref="GuestIdentityMatch.Same" />;
    ///     gone: <see cref="GuestIdentityMatch.Gone" /> (nothing to destroy); another one took the number: refusal "n'est plus celle confirmée".
    ///     Null (nothing confirmed): <see cref="GuestIdentityMatch.Same" />.
    /// </summary>
    /// <remarks>
    ///     <paramref name="stopped" />: wilco has just stopped this VM. The time of the stop does not count: a machine without a marker is proven by
    ///     the full history of its number. The refusal says that the VM was stopped: <see cref="GuestReplacedException" /> when another machine
    ///     is seen, <see cref="GuestIdentityUnprovenException" /> when only the proof is missing.
    /// </remarks>
    Task<GuestIdentityMatch> EnsureSameGuestAsync(GuestIdentity? confirmed, CancellationToken ct, bool stopped = false);

    /// <summary>
    ///     This machine, no longer there, was destroyed in this datacenter since the confirmation (task that ended well); false: not proven (it
    ///     left another way, or the tasks cannot be read).
    /// </summary>
    Task<bool> GetDestroyedAsync(GuestIdentity confirmed, CancellationToken ct);

    /// <summary>
    ///     Single identity gate of bulk or queued actions (power, migration, rollback to the last snapshot, firewall profiles, CPU):
    ///     each named VM (<see cref="GuestTarget.Name" />, the displayed name) is confirmed now (stable markers read from Proxmox, displayed
    ///     name); the returned gate checks it again right before its action with <see cref="EnsureSameGuestAsync" /> (another machine under the number:
    ///     refusal "n'est plus celle confirmée", gone: not found). Without a displayed name: nothing checked.
    /// </summary>
    /// <remarks>
    ///     <paramref name="harmless" />: action that erases nothing (start, maintenance stop), a machine without a marker goes as long as the
    ///     task list shows neither deletion, nor creation, nor restore of its number. <paramref name="clicked" />: confirmed at the click of
    ///     the person on the named machine ("Force stop" of the non-empty node): without marker nor task list, the action goes within the
    ///     "no marker" window counted from this click.
    /// </remarks>
    Task<IGuestGate> ConfirmShownAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct, bool harmless = false, bool clicked = false);

    /// <summary>
    ///     Same gate, on identities taken earlier and kept with a job (<see cref="IGuestGate.Confirmed" />): it still knows the machines of the launch
    ///     after a restart of the API. A machine only renamed since passes, on its stable markers.
    /// </summary>
    IGuestGate KeptGate(IReadOnlyList<GuestIdentity> kept);

    /// <summary>Networks offered to the VM cards: SDN VNets of the datacenter (absent without SDN), then bridges of its node.</summary>
    Task<GuestNetworkChoicesDto> GetNetworkChoicesAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>HA groups of the datacenter (PVE 8); empty without groups or when Proxmox no longer lists them (PVE 9: affinity rules).</summary>
    Task<IReadOnlyList<HaGroupDto>> GetHaGroupsAsync(string datacenterId, int vmId, CancellationToken ct);

    /// <summary>
    ///     Clones a template (lab): linked clone, or full to <paramref name="storage" />, put into
    ///     <paramref name="pool" /> (null: none), on node <paramref name="target" /> (null or template node: in place; another
    ///     node requires a template on shared storage).
    /// </summary>
    Task<OperationResult> CloneTemplateAsync(string datacenterId, int templateVmId, int newVmId, string name, string? pool, bool full, string? storage,
        string? target, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Writes configuration keys (lab: cloud-init, network, tags), audited under
    ///     <paramref name="auditAction" />; <paramref name="details" /> goes to the audit, without secrets.
    /// </summary>
    Task<OperationResult> ConfigureAsync(string datacenterId, int vmId, IReadOnlyDictionary<string, string?> values, string auditAction, string details,
        AppUser user, CancellationToken ct);

    /// <summary>
    ///     Creates an empty VM ("New VM…"): POST /nodes/{node}/qemu with <paramref name="values" /> (vmid and name included), under arming
    ///     veto, audited under VmCreate (success and failure), qmcreate task tracked. Node in maintenance: refused.
    /// </summary>
    Task<OperationResult> CreateVmAsync(string datacenterId, string node, IReadOnlyDictionary<string, string?> values, AppUser user, CancellationToken ct);

    /// <summary>New LXC: POST /nodes/{node}/lxc (template, disks, card), audited in the name of the container about to be born
    ///     (password and keys left out).</summary>
    Task<OperationResult> CreateContainerAsync(string datacenterId, string node, IReadOnlyDictionary<string, string?> values, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Restores a backup to a new machine (PBS › Content): POST /nodes/{node}/qemu (archive) or /lxc
    ///     (ostemplate, restore) on a free number, new MAC addresses (unique), under arming veto, audited under Restore (success and failure),
    ///     task tracked. Node in maintenance: refused. Name and storage of all disks optional (null: those of the backup).
    ///     The copy does not pass itself off as the original: no autostart, tag "restauration" instead of the tags, note
    ///     "copie de restauration", outside any pool (hence of any client). <paramref name="source" />: "compta (21/10 02:55)".
    ///     <paramref name="linkDown" />: network cards unplugged (link_down), read in the backup configuration.
    /// </summary>
    Task<OperationResult> RestoreToNewAsync(string datacenterId, string node, GuestType type, int vmId, string volId, string label, string source,
        bool startAfter, string? name, string? storage, bool linkDown, AppUser user, CancellationToken ct, bool isCopy = true, bool regenerateMac = false,
        bool liveRestore = false, int? bwlimitMbps = null, RestoreExtras? extras = null);

    /// <summary>Deletes a VM and its disks (lab). The VM must be stopped. <paramref name="refusal" /> is asked just before it is sent, after a wait for a lock too: a reason stops it.</summary>
    Task<OperationResult> DestroyAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct, Func<CancellationToken, Task<string?>>? refusal = null);

    /// <summary>Deletion failed on Proxmox after wilco stopped the VM: says that it is off and still there, or that its status cannot be read; null if it runs or is gone.</summary>
    Task<string?> GetKeptAfterStopAsync(string datacenterId, int vmId, string name, string? reason, CancellationToken ct);

    /// <summary>Changes the OS type; taken into account at the next cold start.</summary>
    Task<OperationResult> SetOsTypeAsync(string datacenterId, int vmId, string osType, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Moves the cloud-init drive from an IDE bus to SCSI: VM shut down cleanly if
    ///     it is running, drive recreated on scsiN, VM restarted. Returns the UPID of the restart, or null.
    /// </summary>
    Task<string?> MoveCloudInitToScsiAsync(string datacenterId, int vmId, string ideKey, AppUser user, CancellationToken ct);
}

/// <summary>
///     Operations on VMs/CTs. Every modification goes through <see cref="ExecuteAsync" />:
///     client in write mode (arming veto), audit of success as well as failure, task tracking, invalidation.
/// </summary>
internal sealed partial class GuestOperationsService(
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    IAuditService audit,
    IHubNotifier notifier,
    IConsoleSessionStore consoles,
    ISettingsService settings,
    IJobRunner jobs,
    MaintenanceRegistry maintenances,
    TimeProvider time,
    IIsoService isos,
    Data.IAuditRepository auditLog,
    ICpuTypeService cpus,
    PendingConfigStore pendingConfig,
    IRestoreLine restoreLine,
    IServiceProvider services,
    BackupListCache backupLists,
    ILogger<GuestOperationsService> logger,
    HealthAfterChange? health = null,
    Data.IHaPutBackStore? putBacks = null,
    Modules.Prometheus.IPrometheusHistory? prometheus = null,
    GuestCreationCache? creations = null,
    UsagePeakCache? peaks = null,
    Data.IEvacuationRepository? evacuations = null,
    GuestLives? lives = null,
    Data.IGuestStopStore? stops = null,
    Data.IRelocationStore? moves = null) : IGuestOperationsService, IGuestStateKeeper
{
    /// <summary>The console does not wait longer for the keyboard of "Paste".</summary>
    private static readonly TimeSpan _KeyboardLimit = TimeSpan.FromSeconds(5);

    private static readonly string[] _RrdTimeframes = ["hour", "day", "week", "month", "year"];

    private readonly AsyncTtlCache<SdnNetworks> _Sdn = new(time);

    /// <summary>Last addresses read per VM (VM page); bounded to the VMs opened within the hour.</summary>
    private readonly Prefetch.ViewSnapshot<IReadOnlyList<GuestIpAddress>> _Addresses = new(time);

    /// <summary>End of the VM of each number (<see cref="GuestLives" />): the addresses read before this end are those of the old VM.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), DateTimeOffset> _AddressesEnded = new();

    /// <summary>Silent agents: a single timeout wait per page opening, volumes and addresses combined.</summary>
    private readonly AgentSilence _AgentSilence = new(time);

    /// <summary>Address reading started before the end of the VM of the number: those of the old VM.</summary>
    internal static bool IsOldVmRead(DateTimeOffset? readAt, DateTimeOffset ended) => readAt is { } at && at < ended;

    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var vmId in vmIds.Where(GuestLifeRules.IsGuest))
            _AddressesEnded.AddOrUpdate((datacenterId, vmId), before, (_, known) => known > before ? known : before);
        return Task.CompletedTask;
    }

    /// <summary>Addresses kept in memory only (none before startup): nothing more to forget.</summary>
    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;

    public async Task<GuestDetailDto> GetDetailAsync(string datacenterId, int vmId, bool liveAddresses, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var configTask = reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct);
        var statusTask = reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        // VM already under HA according to the inventory: its HA resource is read at the same time as the configuration and the state.
        var haTask = context.Guest.HaState is not null ? ReadHaResourceAsync(context, reader, ct) : null;
        var raw = PveJson.TextMap(await configTask);
        // "meta: ctime" differs from the kept creation: another VM under this number, its creation will be read again.
        creations?.CheckMeta(context.Datacenter.Id, context.Guest.VmId, GuestConfigParser.CreatedAt(raw));
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        // Agent addresses: read as soon as the configuration is received (VM running according to the inventory), without waiting for the state.
        var addressesTask = liveAddresses && context.Guest.IsRunning ? ReadIpAddressesAsync(context, reader, config, ct) : null;
        // Firewall (at the top of the page): read only if a card has "firewall" ticked, without delaying the page if it is unreadable.
        // Always read: the "Firewall" card of the page also says "disabled" for a VM without a filtered card (lab).
        var firewallTask = context.Guest.IsTemplate ? null : ReadFirewallAsync(context, reader, ct);
        // Pending config changes: only for a running VM (when stopped, Proxmox applies everything at start).
        var pendingTask = context.Guest is { IsRunning: true, IsTemplate: false } ? ReadPendingConfigAsync(context, reader, ct) : null;
        var status = await statusTask;
        var guest = context.Guest with { Status = status.Status ?? context.Guest.Status };
        var haManaged = status.Ha?.Managed == 1 || guest.HaState is not null;
        var (cpuHotplug, memoryHotplug) = GuestConfigEdit.Hotplug(guest.Type == GuestType.Lxc, raw.GetValueOrDefault("hotplug"),
            raw.GetValueOrDefault("numa") == "1");
        var haResource = haManaged ? await (haTask ?? ReadHaResourceAsync(context, reader, ct)) : null;
        var (firewallEnabled, firewallRules) = firewallTask is null ? (false, (int?)null) : await firewallTask;
        // Container features that Proxmox reserves to root: the options dialog knows whether the maintenance key can write them (database read).
        var containerKeyReady = guest.Type == GuestType.Lxc && await KeyReadyAsync(context.Datacenter.Id, context.Guest.Node, ct);
        IReadOnlyList<GuestIpAddress> addresses = !guest.IsRunning ? []
            : liveAddresses ? await (addressesTask ?? ReadIpAddressesAsync(context, reader, config, ct))
            : GuestIpRules.ReadsLive(guest.Type, guest.IsRunning, config.Agent) ? GuestIpParser.AddressesFromConfig(config.Networks)
            : [];
        var pending = guest is { IsRunning: true, IsTemplate: false } ? await (pendingTask ?? ReadPendingConfigAsync(context, reader, ct)) : null;
        var share = CpuBulkRules.Shape(raw);

        return new GuestDetailDto
        {
            Datacenter = context.Datacenter.ToRef(),
            Summary = guest,
            QmpStatus = status.QmpStatus,
            HaManaged = haManaged,
            HaGroup = haResource?.Group,
            HaComment = string.IsNullOrWhiteSpace(haResource?.Comment) ? null : haResource.Comment.Trim(),
            HaMaxRestart = haResource?.MaxRestart,
            HaMaxRelocate = haResource?.MaxRelocate,
            Addresses = addresses,
            ConfiguredAddresses = GuestIpParser.ConfiguredAddresses(config.Networks, raw),
            IpAddresses = addresses.Select(a => a.Address).ToList(),
            CpuHotplug = cpuHotplug,
            MemoryHotplug = memoryHotplug,
            DiskHotplug = GuestConfigEdit.DiskHotplug(raw.GetValueOrDefault("hotplug")),
            HaState = status.Ha?.State ?? guest.HaState,
            Onboot = config.Onboot,
            Startup = StartupRules.Parse(raw.GetValueOrDefault("startup")),
            Protected = config.Protected,
            OsType = config.OsType,
            Sockets = config.Sockets,
            Cores = config.Cores,
            Vcpus = config.Vcpus,
            CpuLimit = share.Limit,
            CpuUnits = share.Units,
            MemoryMb = config.MemoryMb,
            MemoryShares = Shares(raw),
            Bios = config.Bios,
            Machine = config.Machine,
            Agent = config.Agent,
            Description = config.Description,
            Disks = config.Disks,
            Networks = config.Networks,
            Container = guest.Type == GuestType.Lxc ? ContainerOptionsRules.Read(raw) with { KeyReady = containerKeyReady, RootAllowed = RootAllowed(context.Datacenter.Id) } : null,
            NewDiskKey = guest.Type == GuestType.Lxc ? null : DiskAddRules.NextKey(config.Disks, raw.Keys),
            ScsiController = raw.GetValueOrDefault("scsihw"),
            AllowedActions = GuestPowerRules.Allowed(guest.Type, guest.Status, status.QmpStatus, guest.IsTemplate),
            ConsoleUrl = await ConsoleUrlAsync(context, ct),
            HasSerial = guest.Type == GuestType.Qemu && ConsoleModeRules.HasSerial(raw.GetValueOrDefault("serial0")),
            BootOrder = guest.Type == GuestType.Qemu ? raw.GetValueOrDefault("boot") : null,
            ConfigVersion = GuestLockRules.ConfigVersion(raw),
            VgaIsSerial = guest.Type == GuestType.Qemu && ConsoleModeRules.VgaIsSerial(raw.GetValueOrDefault("vga")),
            FirewallEnabled = firewallTask is null ? null : firewallEnabled,
            FirewallRules = firewallRules,
            CreatedAt = GuestConfigParser.CreatedAt(raw),
            PendingConfig = pending
        };
    }

    /// <summary>VM firewall: enabled or not, and its number of rules (null: unreadable, or firewall off).</summary>
    private async Task<(bool Enabled, int? Rules)> ReadFirewallAsync(GuestContext context, ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            // Firewall enabled at the last reading: rules read at the same time as the options (one round trip less before the page);
            // otherwise (most VMs) after the options, and only if it is enabled (one call less). Unreadable: firewall unreadable.
            var rulesPath = Prefetch.PrefetchRules.FirewallRulesPath(context.Path);
            var rulesTask = Prefetch.FirewallHints.ReadRulesInParallel(context.Datacenter.Id, context.Path) ? reader.GetAsync<JsonElement>(rulesPath, ct: ct) : null;
            var optionsTask = reader.GetAsync<JsonElement>($"{context.Path}/firewall/options", ct: ct);
            try
            {
                var (enabled, _) = NetworkParsers.Options(await optionsTask);
                Prefetch.FirewallHints.Note(context.Datacenter.Id, context.Path, enabled);
                return enabled ? (true, NetworkParsers.Rules(await (rulesTask ?? reader.GetAsync<JsonElement>(rulesPath, ct: ct))).Count) : (false, null);
            }
            finally
            {
                // Useless rules (firewall off, options unreadable): their possible failure is observed, never propagated.
                _ = rulesTask?.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            }
        }
        catch (ApiException ex)
        {
            logger.LogDebug(ex, "Pare-feu de {Path} illisible", context.Path);
            return (false, null);
        }
    }

    public async Task<IReadOnlyList<GuestIpAddress>> GetAddressesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var config = GuestConfigParser.Parse(context.Guest.Type, PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct)));
        return await ReadIpAddressesAsync(context, reader, config, ct);
    }

    public async Task<IReadOnlyList<GuestIpAddress>> GetKnownAddressesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        // Scope first (404 out of scope), within the request; the background reread finds the VM again (migrated in the meantime) without the caller.
        await inventory.FindGuestAsync(datacenterId, vmId, ct);
        _Addresses.Prune(time.GetUtcNow() - TimeSpan.FromHours(1));
        var view = vmId.ToString(CultureInfo.InvariantCulture);
        // Addresses read before the end of the VM of the number: those of the old VM, never served to the new one (read again and awaited).
        var oldVm = _AddressesEnded.TryGetValue((datacenterId, vmId), out var ended) && IsOldVmRead(_Addresses.ReadAt(datacenterId, view), ended);
        return await _Addresses.GetAsync(datacenterId, view, token => GetAddressesAsync(datacenterId, vmId, token), TimeSpan.Zero, oldVm, ct);
    }

    public async Task<IReadOnlyList<GuestFileSystemDto>> GetFileSystemsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest is not { Type: GuestType.Qemu, IsRunning: true })
            return [];
        var timeout = settings.AgentTimeout();
        if (_AgentSilence.IsSilent(datacenterId, vmId))
            return [];
        try
        {
            var data = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/agent/get-fsinfo", null, timeout, ct);
            _AgentSilence.MarkAnswered(datacenterId, vmId);
            return [.. GuestFsParser.FromAgent(data).Select(v => new GuestFileSystemDto(v.Mount, v.Type, v.TotalBytes, v.UsedBytes))];
        }
        catch (ApiException ex)
        {
            if (AgentSilence.IsTimeout(ex))
                _AgentSilence.MarkSilent(datacenterId, vmId, timeout);
            logger.LogDebug("Volumes de la VM {VmId} illisibles : {Message}", vmId, ex.Message);
            return [];
        }
    }

    public async Task<GuestLiveDto> GetLiveAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        JsonElement status;
        try
        {
            status = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/status/current", ct: ct);
        }
        catch (ApiException)
        {
            // Migrated in the meantime (Lab, 502 "Configuration file … does not exist" on the old node): read again on its current node.
            var fresh = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
            if (fresh.Guest.Node == context.Guest.Node)
                throw;
            inventory.Invalidate(datacenterId);
            context = fresh;
            status = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/status/current", ct: ct);
        }

        return GuestLiveParser.Parse(status, time.GetUtcNow(), context.Guest.Type == GuestType.Lxc);
    }

    public async Task<IReadOnlyList<RrdPoint>> GetRrdAsync(string datacenterId, int vmId, string timeframe, CancellationToken ct)
    {
        if (!_RrdTimeframes.Contains(timeframe))
            throw ApiException.Validation(Messages.Validation_Timeframe);

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        // History kept by number (Proxmox like Prometheus): cut at the creation of this VM, never that of an old one with the same number. Creation
        // read once per VM then kept (GuestCreationCache): a history read again rereads neither the configuration nor the tasks.
        var created = creations is null
            ? GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, ct)
            : creations.GetAsync(context.Datacenter.Id, context.Guest.VmId,
                token => GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, token), ct);
        // Fine-grained Prometheus history when it is configured and answers; otherwise (or on error) that of Proxmox, as before.
        if (prometheus is not null
            && await prometheus.GuestAsync(context.Datacenter.Id, context.Guest.Type == GuestType.Lxc, vmId, timeframe, ct) is { } fine)
            return GuestCreationRules.SinceCreation(fine, p => p.Time, (await created).Latest);
        var points = await clients.CreateReader(context.Datacenter).GetAsync<List<PveRrdPoint>>($"{context.Path}/rrddata",
            new Dictionary<string, string?> { ["timeframe"] = timeframe, ["cf"] = "AVERAGE" }, ct);

        // Cut at creation before removing the empty slots: without them, the last point of the old VM (05:32) seemed to last until the
        // first of the new one (23:18) and stayed.
        var born = (await created).Latest;
        var all = GuestCreationRules.SinceCreation(points, p => DateTimeOffset.FromUnixTimeSeconds(p.Time), born)
            .Where(p => p.Cpu is not null || p.Mem is not null)
            .Select(p => new RrdPoint
            {
                Time = DateTimeOffset.FromUnixTimeSeconds(p.Time), Cpu = p.Cpu, MemUsed = p.Mem, MemTotal = p.MaxMem, NetIn = p.NetIn, NetOut = p.NetOut,
                DiskRead = p.DiskRead, DiskWrite = p.DiskWrite, PressureCpu = p.PressureCpuSome / 100
            })
            .ToList();
        return all;
    }

    /// <summary>Original operation of a rerun, read again in the audit (its entries only); unknown: null.</summary>
    private async Task<OperationDto?> RetryOriginAsync(string retryOf, CancellationToken ct)
    {
        if (OperationNumber.SearchKey(retryOf) is not { } key)
            return null;
        var page = await auditLog.QueryAsync(new AuditQuery { Search = key, PageSize = 50 }, ct);
        var entries = page.Items.Where(e => e.OperationNumber is not null && OperationNumber.Matches(e.OperationNumber, key)).OrderBy(e => e.Id).ToList();
        return entries.Count == 0 ? null : new OperationDto { Number = entries[0].OperationNumber!, Entries = entries };
    }

    public Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, AppUser user, CancellationToken ct) =>
        PowerAsync(datacenterId, vmId, action, null, user, ct);

    public Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? options, AppUser user, CancellationToken ct) =>
        PowerAsync(datacenterId, vmId, action, options, null, user, ct);

    public async Task<OperationResult> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? options, string? retryOf, AppUser user,
        CancellationToken ct)
    {
        // "Retry": only a readable operation number is noted in the audit, never free text.
        var retried = OperationRetryRules.Note(retryOf);
        if (!string.IsNullOrWhiteSpace(retryOf) && retried is null)
            throw ApiException.Validation(Messages.Validation_RetryOf);
        // Timeout and forced stop: "Shut down" only, timeout within bounds (checked again here, never left to the front end alone).
        if (ProxmoxValidator.Shutdown(action, options) is { } optionsError)
            throw ApiException.Validation(optionsError);
        // The number is only noted if it designates a failed operation of the same action on this VM; otherwise the action goes without reference.
        if (retried is not null && !OperationRetryRules.Matches(await RetryOriginAsync(retryOf!, ct), datacenterId, vmId, action))
        {
            logger.LogWarning("Réessayer : opération {RetryOf} sans rapport avec {Action} de {VmId} ({Datacenter}), renvoi non noté", retried, action, vmId, datacenterId);
            retried = null;
        }

        var context = await FindForActionAsync(datacenterId, vmId, user, AuditActions.FromPower(action), ct);

        // State read again at the source: the cached inventory can be a few seconds late.
        PveGuestStatus status;
        try
        {
            status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        }
        catch (ApiException ex)
        {
            // Proxmox unreachable or failing before the write: the action is audited as failed.
            throw await RefusedAsync(context, user, AuditActions.FromPower(action), ex);
        }

        var current = status.Status ?? context.Guest.Status;
        if (!GuestPowerRules.IsAllowed(action, context.Guest.Type, current, status.QmpStatus, context.Guest.IsTemplate))
        {
            // Readable reason: a template never starts; otherwise the state in French ("en pause" from the QMP state). The refusal is audited.
            var refusal = context.Guest.IsTemplate
                ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_TemplateNotAllowed, ActionWords.Of(action), context.DisplayName)
                : string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_ActionNotAllowed, ActionWords.Of(action), context.DisplayName,
                    GuestFacts.StatusLabel(GuestFacts.EffectiveStatus(current, status.QmpStatus)));
            throw await RefusedAsync(context, user, AuditActions.FromPower(action), ApiException.InvalidState(refusal));
        }

        if (action is PowerAction.Start or PowerAction.Resume && await TwinRunsAsync(context, ct) is { } twin)
            throw await RefusedAsync(context, user, AuditActions.FromPower(action), ApiException.InvalidState(twin));

        // Force stop during a clean shutdown: the clean shutdown is interrupted at once (overrule-shutdown, Proxmox 8.1). Never under HA:
        // Proxmox refuses the option ("Not applicable for HA resources"), the stop then goes through the HA manager as is.
        var overrule = action == PowerAction.Stop && string.IsNullOrEmpty(context.Guest.HaState) && await ShutdownRunningAsync(context, ct);
        var form = action switch
        {
            PowerAction.Shutdown => ShutdownRules.Form(options, (int)settings.GetInteger(OperationsSettings.ShutdownTimeoutSeconds)),
            PowerAction.Stop when overrule => new Dictionary<string, string?> { ["overrule-shutdown"] = "1" },
            _ => null
        };

        var result = await ExecuteAsync(context, user, AuditActions.FromPower(action), PowerDescription(action, context.Guest.Name),
            OperationRetryRules.Detail(action == PowerAction.Shutdown ? ShutdownRules.Detail(options) : null, retried),
            async client =>
            {
                // Read again: the wait for a lock may have lasted hours, and the other VM of a move started meanwhile.
                if (action is PowerAction.Start or PowerAction.Resume && await TwinRunsAsync(context, ct) is { } late)
                    throw ApiException.InvalidState(late);
                return await client.PostAsync($"{context.Path}/status/{action.ToString().ToLowerInvariant()}", form, ct);
            }, ct: ct);
        // wilco's Restart: stop then start by Proxmox, which applies the pending config changes (Reset does not).
        if (action == PowerAction.Reboot)
            pendingConfig.Forget(context.Datacenter.Id, vmId);
        return result;
    }

    public async Task<IReadOnlyList<AuditEntryDto>> GetGuestOperationsAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        // VM resolved (caller's scope included); the history follows the datacenter, not the node (migrations included).
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var count = (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmOperationCount));
        // Since when the VM exists (only its operations): its creation minus a margin, from the log and tasks like its backups
        // (a clone inherits the date of the template); if unknown, the last deletion of a VM with the same number alone bounds the history.
        var created = await GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, ct);
        return await auditLog.GetGuestOperationsAsync(context.Datacenter.Id, context.Guest.VmId, count, created.Latest - ClientRules.CreationSlack, ct);
    }

    public async Task<GuestIdentity> CaptureIdentityAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var raw = await clients.RawConfigAsync(context, ct);
        return await IdentityOfAsync(context, vmId, raw, ct);
    }

    /// <summary>Identity confirmed now: name, stable markers, type, configuration version, time and tasks that recreate this number.</summary>
    private async Task<GuestIdentity> IdentityOfAsync(GuestContext context, int vmId, Dictionary<string, string> raw, CancellationToken ct) =>
        Baseline(context.Datacenter.Id, vmId, ConfigName(raw) ?? context.Guest.Name, raw,
            ReplacingTasks(await ClusterTasksAsync(context.Datacenter, vmId, ct), vmId), await OfflineNodesAsync(context.Datacenter, ct));

    /// <summary>
    ///     Single constructor of an identity (qualification R18): every capture (gate of an action, bulk gate, baseline resume, snapshot markers)
    ///     goes through here and provides its tasks and offline nodes noted now (null: unreadable, previous rule). GuestIdentityBaselineGuardTests.
    /// </summary>
    private GuestIdentity Baseline(string datacenterId, int vmId, string name, Dictionary<string, string> raw, IReadOnlyList<string>? tasks,
        IReadOnlyList<string>? offlineNodes) =>
        new GuestIdentity(datacenterId, vmId, name, GuestConfigParser.CreatedAt(raw), GuestIdentityRules.Fingerprint(raw))
        {
            Kind = GuestIdentityRules.Kind(raw), Digest = GuestIdentityRules.Digest(raw), CapturedAt = time.GetUtcNow(), Tasks = tasks, OfflineNodes = offlineNodes
        };

    /// <summary>Nodes offline now (identity baseline); null if the list is unreadable (never a "none").</summary>
    private async Task<IReadOnlyList<string>?> OfflineNodesAsync(Data.DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            return [.. (await inventory.GetNodesAsync(datacenter, ct) ?? []).Where(n => !n.Online).Select(n => n.Name)];
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Nœuds de {Datacenter} illisibles pour l'identité : {Message}", datacenter.Name, ex.Message);
            return null;
        }
    }

    /// <summary>Tasks of /cluster/tasks that delete, recreate or restore this number; null if the list is unreadable (never a "nothing since").</summary>
    private static IReadOnlyList<string>? ReplacingTasks(List<PveTaskListItem>? tasks, int vmId) =>
        tasks is null ? null : GuestIdentityRules.ReplacingTasks(tasks.Select(t => (t.Type, t.Id, t.Upid, t.Status)), vmId);

    /// <summary>
    ///     Identity baseline resumed after a wilco step of the same operation (<paramref name="own" />: its tasks, null for a write
    ///     without a task): config read again now, tasks that replace this number read again. Null (baseline kept) if the VM or the tasks are unreadable,
    ///     if a wilco task has not finished without error or if another task deleted, recreated or restored this number (<see cref="GuestIdentityRules.Rebaselines" />).
    /// </summary>
    private async Task<GuestIdentity?> RebaselineAsync(GuestIdentity confirmed, IReadOnlyCollection<string?> own, GuestIdentity? snapshot, CancellationToken ct)
    {
        GuestContext context;
        try
        {
            context = await inventory.FindGuestAsync(confirmed.DatacenterId, confirmed.VmId, ct);
        }
        catch (ApiException)
        {
            return null;
        }

        var tasks = await ClusterTasksAsync(context.Datacenter, confirmed.VmId, ct);
        var rows = tasks?.Select(t => (t.Type, t.Id, t.Upid, t.Status)).ToList();
        if (!GuestIdentityRules.Rebaselines(confirmed.Tasks, rows, own, confirmed.VmId))
            return null;
        var raw = await clients.RawConfigAsync(context, ct);
        var after = Baseline(confirmed.DatacenterId, confirmed.VmId, ConfigName(raw) ?? context.Guest.Name, raw,
            GuestIdentityRules.ReplacingTasks(rows!, confirmed.VmId), await OfflineNodesAsync(context.Datacenter, ct));
        // The wilco step only explains the vmgenid (and the name put back by a rollback): another machine under the number keeps the baseline.
        // After a rollback to a snapshot by wilco: the markers of the snapshot configuration count too (card replaced since: old MAC).
        return GuestIdentityRules.RebaselineAfterRollback(confirmed, snapshot, after) ? after : null;
    }

    /// <summary>
    ///     Markers of the configuration of a snapshot (GET …/snapshot/{nom}/config) of the VM that just passed the gate; null if unreadable
    ///     (the baseline then remains the simple rule).
    /// </summary>
    private async Task<GuestIdentity?> SnapshotIdentityAsync(string datacenterId, int vmId, string snapshot, CancellationToken ct)
    {
        try
        {
            var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
            var raw = PveJson.TextMap(await clients.CreateReader(context.Datacenter)
                .GetAsync<JsonElement>($"{context.Path}/snapshot/{Uri.EscapeDataString(snapshot)}/config", ct: ct));
            // Expected markers only (never a gate baseline): neither tasks nor offline nodes.
            return Baseline(datacenterId, vmId, ConfigName(raw) ?? context.Guest.Name, raw, null, null);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Configuration du snapshot {Snapshot} de la VM {VmId} illisible : {Message}", snapshot, vmId, ex.Message);
            return null;
        }
    }

    /// <summary>/cluster/tasks of the datacenter; null if the list is unreadable.</summary>
    private async Task<List<PveTaskListItem>?> ClusterTasksAsync(Data.DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        try
        {
            return await clients.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct) ?? [];
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Tâches de {Datacenter} illisibles pour l'identité de la VM {VmId}", datacenter.Name, vmId);
            return null;
        }
    }

    public Task<GuestIdentityMatch> EnsureSameGuestAsync(GuestIdentity? confirmed, CancellationToken ct, bool stopped = false) =>
        EnsureKnownGuestAsync(confirmed, false, stopped, ct);

    /// <summary>Same; <paramref name="renamed" />: a new name since a long job began is not another machine when its stable markers are the same.</summary>
    private async Task<GuestIdentityMatch> EnsureKnownGuestAsync(GuestIdentity? confirmed, bool renamed, bool stopped, CancellationToken ct)
    {
        try
        {
            return await EnsureSameGuestAsync(confirmed, stopped, false, null, ct, renamed, stopped);
        }
        catch (Exception ex) when (stopped && ex is not (GuestReplacedException or GuestIdentityUnprovenException)
                                           && (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new GuestIdentityUnprovenException(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Stopped_Unread, confirmed!.VmId, confirmed.Name,
                ex.Message.TrimEnd('.')));
        }
    }

    public async Task<bool> GetDestroyedAsync(GuestIdentity confirmed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(confirmed);
        var datacenter = await inventory.GetDatacenterAsync(confirmed.DatacenterId, ct);
        // The list of the cluster only keeps the recent tasks: the history of the nodes completes it.
        if (await ClusterTasksAsync(datacenter, confirmed.VmId, ct) is { } recent
            && GuestIdentityRules.Destroyed(confirmed.Tasks, recent.Select(t => (t.Type, t.Id, t.Upid, t.Status)), confirmed.VmId))
            return true;
        var (pages, _) = await HistoryAsync(datacenter, confirmed, ct);
        return pages is not null && GuestIdentityRules.Destroyed(confirmed.Tasks, pages.SelectMany(p => p), confirmed.VmId);
    }

    /// <summary>
    ///     Full task history of the number since the confirmation, on every node of the cluster (a recreation can happen on any of
    ///     them): <see cref="GuestIdentityRules.ReplacedInHistory" />; null if a node is unreadable, offline since the confirmation, or a
    ///     batch truncated; Blocker: the missing node (null: another reason).
    /// </summary>
    private async Task<(bool? Replaced, string? Blocker)> ReplacedInHistoryAsync(Data.DatacenterRecord datacenter, GuestIdentity confirmed, CancellationToken ct)
    {
        var (pages, blocker) = await HistoryAsync(datacenter, confirmed, ct);
        return pages is null
            ? (null, blocker)
            : (GuestIdentityRules.ReplacedInHistory(confirmed.Tasks, pages, (int)settings.GetInteger(OperationsSettings.IdentityHistoryPage), confirmed.VmId), null);
    }

    /// <summary>Tasks of the number since the confirmation, one batch per node; null if a node cannot be read (Blocker: which one, when known).</summary>
    private async Task<(IReadOnlyList<IReadOnlyList<(string? Type, string? Id, string? Upid, string? Status)>>? Pages, string? Blocker)> HistoryAsync(
        Data.DatacenterRecord datacenter, GuestIdentity confirmed, CancellationToken ct)
    {
        if (confirmed.CapturedAt is not { } at)
            return (null, null);
        IReadOnlyList<string> names;
        try
        {
            var nodes = await inventory.GetNodesAsync(datacenter, ct);
            // A node already offline at confirmation and still offline could not create nor restore anything: skipped (GuestIdentityRules.HistoryNodes).
            var (read, blocker) = GuestIdentityRules.HistoryNodes(nodes.Select(n => (n.Name, n.Online)), confirmed.OfflineNodes);
            if (blocker is not null)
                return (null, blocker);
            names = read;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Nœuds de {Datacenter} illisibles pour l'historique de la VM {VmId} : {Message}", datacenter.Name, confirmed.VmId, ex.Message);
            return (null, null);
        }

        var reader = clients.CreateReader(datacenter);
        var slack = TimeSpan.FromSeconds(settings.GetInteger(OperationsSettings.IdentityHistorySlackSeconds));
        var pageSize = (int)settings.GetInteger(OperationsSettings.IdentityHistoryPage);
        var since = (at - slack).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var id = confirmed.VmId.ToString(CultureInfo.InvariantCulture);
        var pages = new List<IReadOnlyList<(string? Type, string? Id, string? Upid, string? Status)>>();
        foreach (var node in names)
        {
            try
            {
                var page = await reader.GetAsync<List<PveTaskListItem>>(
                    $"nodes/{Uri.EscapeDataString(node)}/tasks?vmid={id}&since={since}&source=all&limit={pageSize}", ct: ct) ?? [];
                pages.Add([.. page.Select(t => (t.Type, t.Id, t.Upid, t.Status))]);
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning("Historique des tâches de {Node} ({Datacenter}) illisible pour la VM {VmId} : {Message}", node, datacenter.Name, confirmed.VmId,
                    ex.Message);
                return (null, node);
            }
        }

        return (pages, null);
    }

    /// <summary>
    ///     Identity gate; <paramref name="harmless" /> (start, resume, maintenance stop): a machine without a marker goes even
    ///     after the window, if the full history of its number on all nodes can be read and shows neither deletion, nor creation, nor restore
    ///     since the confirmation; <paramref name="clicked" /> (machine shown, then confirmed at the click <paramref name="clickedAt" />): without a task
    ///     list, it goes within the window counted from the click, never when the history shows a recreation.
    /// </summary>
    private async Task<GuestIdentityMatch> EnsureSameGuestAsync(GuestIdentity? confirmed, bool harmless, bool clicked, DateTimeOffset? clickedAt, CancellationToken ct,
        bool renamed = false, bool stopped = false)
    {
        if (confirmed is null)
            return GuestIdentityMatch.Same;
        GuestContext context;
        try
        {
            context = await inventory.FindGuestAsync(confirmed.DatacenterId, confirmed.VmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return GuestIdentityMatch.Gone;
        }

        // Configuration and tasks read again from Proxmox (never the kept inventory): the machine that carries the number now (GuestIdentityRules.Judge).
        var raw = await clients.RawConfigAsync(context, ct);
        var name = ConfigName(raw) ?? context.Guest.Name;
        // Identity kept since the launch of a long job: a name changed since is not another machine, its stable markers decide.
        if (renamed && GuestIdentityRules.HasStableMarker(confirmed.CreatedAt, confirmed.Fingerprint))
            confirmed = confirmed with { Name = name };
        var now = new GuestObservation(name, GuestIdentityRules.Kind(raw), GuestConfigParser.CreatedAt(raw), GuestIdentityRules.Fingerprint(raw),
            GuestIdentityRules.Digest(raw));
        var tasks = await ClusterTasksAsync(context.Datacenter, confirmed.VmId, ct);
        var replaced = GuestIdentityRules.ReplacedSince(confirmed.Tasks, ReplacingTasks(tasks, confirmed.VmId));
        // Deleted or created under this number since the confirmation (task finished without error): another machine, even recreated identically.
        var recreated = GuestIdentityRules.RecreatedSince(confirmed.Tasks,
            tasks is null ? null : GuestIdentityRules.RecreatingTasks(tasks.Select(t => (t.Type, t.Id, t.Upid, t.Status)), confirmed.VmId));
        var verdict = GuestIdentityRules.Judge(confirmed, now, replaced, recreated);
        var window = TimeSpan.FromSeconds(settings.GetInteger(OperationsSettings.IdentityNoMarkerSeconds));
        var unread = clicked && (confirmed.Tasks is null || tasks is null);
        // No marker, action that erases nothing or click without a list: /cluster/tasks only keeps the recent ones, the full history of the number decides.
        var (history, blocker) = verdict == GuestIdentityVerdict.Unknown && (harmless && !replaced || unread)
            ? await ReplacedInHistoryAsync(context.Datacenter, confirmed, ct)
            : (null, null);
        if (history == true)
            replaced = true;
        var harmlessProven = harmless && history == false;
        var clickedFree = unread && history != true;
        // The click never replaces the baseline (machine shown): it only makes the "no list" window start at the time of the click.
        var windowBase = clickedFree && clickedAt is { } click ? confirmed with { CapturedAt = click } : confirmed;
        if (GuestIdentityRules.Proceeds(verdict, windowBase, time.GetUtcNow(), window, replaced, harmlessProven, clickedFree))
            return GuestIdentityMatch.Same;
        logger.LogWarning("VM {VmId} de {Datacenter} : identité {Verdict} ({Name}, confirmée : {Confirmed}), geste refusé", confirmed.VmId,
            context.Datacenter.Name, verdict, name, confirmed.Name);
        if (stopped)
        {
            // A list that cannot be read is not the sign of another machine: the full history says it, when it can be read.
            var seen = recreated || history == true || replaced && confirmed.Tasks is not null && tasks is not null
                       || GuestIdentityRules.Judge(confirmed, now, false) == GuestIdentityVerdict.Different;
            if (!seen && history is null && blocker is null)
                (history, blocker) = await ReplacedInHistoryAsync(context.Datacenter, confirmed, ct);
            throw seen || history == true
                ? new GuestReplacedException(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Stopped_Replaced, confirmed.VmId, confirmed.Name, name))
                : new GuestIdentityUnprovenException(blocker is null
                    ? string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Stopped_History, confirmed.VmId, confirmed.Name)
                    : string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Stopped_Node, confirmed.VmId, confirmed.Name, blocker));
        }

        // Nothing shows another machine, only the history of a node is missing: "not proven", never "replaced".
        if (verdict == GuestIdentityVerdict.Unknown && !replaced && history is null && blocker is not null
            && string.Equals(confirmed.Name, name, StringComparison.Ordinal))
            throw new GuestIdentityUnprovenException(string.Format(CultureInfo.CurrentCulture, Messages.GuestIdentity_Unproven, confirmed.VmId, blocker));
        throw ApiException.InvalidState(GuestIdentityRules.RefusalMessage(confirmed, now, verdict, replaced, window, recreated));
    }

    /// <summary>
    ///     Current name of a machine renamed since a wilco job: stable markers taken at the job (<paramref name="known" />), all equal now
    ///     (same judge, name aside), and no task that deletes, recreates or restores this number since;
    ///     otherwise null (the displayed name remains the baseline).
    /// </summary>
    private static string? RenamedSince(GuestIdentity known, Dictionary<string, string> raw, List<PveTaskListItem>? tasks)
    {
        if (ConfigName(raw) is not { } current || current == known.Name || !GuestIdentityRules.HasStableMarker(known.CreatedAt, known.Fingerprint))
            return null;
        var now = new GuestObservation(current, GuestIdentityRules.Kind(raw), GuestConfigParser.CreatedAt(raw), GuestIdentityRules.Fingerprint(raw),
            GuestIdentityRules.Digest(raw));
        var replaced = GuestIdentityRules.ReplacedSince(known.Tasks, ReplacingTasks(tasks, known.VmId));
        var recreated = GuestIdentityRules.RecreatedSince(known.Tasks,
            tasks is null ? null : GuestIdentityRules.RecreatingTasks(tasks.Select(t => (t.Type, t.Id, t.Upid, t.Status)), known.VmId));
        return !replaced && GuestIdentityRules.Judge(known with { Name = current }, now, replaced, recreated) == GuestIdentityVerdict.Same ? current : null;
    }

    /// <summary>Name of the VM ("name") or of the container ("hostname") in its configuration; null if missing.</summary>
    private static string? ConfigName(Dictionary<string, string> raw) =>
        raw.GetValueOrDefault("name") is { Length: > 0 } name ? name : raw.GetValueOrDefault("hostname") is { Length: > 0 } host ? host : null;

    public async Task<GuestCreation> GetCreationAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        return creations is null
            ? await GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, ct)
            : await creations.GetAsync(context.Datacenter.Id, context.Guest.VmId,
                token => GuestCreationReader.ReadAsync(clients.CreateReader(context.Datacenter), context, auditLog, settings, token), ct);
    }

    public async Task<DateTimeOffset?> GetCreatedAtAsync(string datacenterId, int vmId, CancellationToken ct) =>
        await CreatedAtAsync(await inventory.FindGuestAsync(datacenterId, vmId, ct), ct);

    /// <summary>Creation date of the VM (meta ctime); null if it is unreadable or missing.</summary>
    private async Task<DateTimeOffset?> CreatedAtAsync(GuestContext context, CancellationToken ct)
    {
        try
        {
            var raw = await clients.RawConfigAsync(context, ct);
            return GuestConfigParser.CreatedAt(raw);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Configuration de {VmId} illisible : historique depuis la dernière suppression seulement ({Message})", context.Guest.VmId, ex.Message);
            return null;
        }
    }

    public async Task<IReadOnlyList<TaskDto>> GetGuestTasksAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        var count = (int)Math.Max(1, settings.GetInteger(InterfaceSettings.VmTaskCount));

        // Tasks of the current node (history) + recent tasks of the cluster (those from before a migration). source=all: without it,
        // Proxmox only lists finished tasks (archive), not those in progress.
        var nodeTask = reader.GetAsync<List<PveTaskListItem>>($"nodes/{context.Guest.Node}/tasks",
            new Dictionary<string, string?> { ["vmid"] = id, ["limit"] = count.ToString(CultureInfo.InvariantCulture), ["source"] = "all" }, ct);
        var clusterTask = reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        var items = (await nodeTask).Concat((await clusterTask).Where(t => t.Id == id));

        // Reused VMID: the tasks of the VM deleted before (up to its "Deletion") are not shown on the new one.
        var tasks = GuestTaskHistory.CurrentGuestOnly(items
                .Where(t => t.Upid is not null)
                .DistinctBy(t => t.Upid)
                .Select(t => TaskQueryService.ToDto(context.Datacenter, t) with { TargetName = context.Guest.Name }))
            .OrderByDescending(t => t.StartedAt)
            .Take(count)
            .ToList();
        // Task started by wilco: who started it and its number (otherwise "started in Proxmox" for a stop started from here).
        var tracked = tracker.GetRecent().Where(t => t.DatacenterId == context.Datacenter.Id).GroupBy(t => t.Upid, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        tasks = [.. tasks.Select(t => tracked.TryGetValue(t.Upid, out var mine) ? TaskDisplay.Merge(t, mine) : t)];
        // Task that is a step of a job (evacuation, maintenance…): link to the operation page.
        var linked = await jobs.LinkTasksAsync(await TaskLaunches.ReadAsync(auditLog, tasks, logger, ct), ct);
        // Package update in progress in this VM (local task, absent from Proxmox): the page shows its bar as soon as it opens.
        var updating = tracked.Values.Where(t => !t.IsFinished && PackageBarRules.IsUpdateOf(t, context.Datacenter.Id, vmId));
        return [.. updating.Select(t => t with { TargetName = context.Guest.Name }), .. linked];
    }

    public async Task<GuestNetworkChoicesDto> GetNetworkChoicesAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var interfacesTask = reader.GetAsync<JsonElement>($"nodes/{context.Guest.Node}/network", ct: ct);
        var sdn = new SdnNetworks([], []);
        try
        {
            // Same VNets for all the VMs of the datacenter: kept for the duration of the setting (a failed reading is not kept).
            sdn = await _Sdn.GetOrAddAsync(context.Datacenter.Id,
                TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ProxmoxSettings.SdnCacheSeconds))),
                token => ReadSdnAsync((path, t) => reader.GetAsync<JsonElement>(path, ct: t), context.Datacenter.Name, logger, token), ct);
        }
        catch (ProxmoxApiException ex)
        {
            // SDN absent (package not installed, old PVE) or unreadable (SDN.Audit right): the node bridges only.
            logger.LogInformation("VNets SDN de {Datacenter} illisibles : {Message}", context.Datacenter.Name, ex.Message);
        }

        return new GuestNetworkChoicesDto
        {
            Node = context.Guest.Node, Choices = GuestNetworkChoices.Build(sdn.Vnets, sdn.Subnets, NodeParsers.Network(await interfacesTask))
        };
    }

    /// <summary>
    ///     Networks offered for a card, to check the choice before sending; reading refused or failed (audit right missing on the node):
    ///     no list, hence no check, Proxmox decides.
    /// </summary>
    private async Task<IReadOnlyList<NetworkChoiceDto>> ReadNetworkChoicesOrNoneAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            return (await GetNetworkChoicesAsync(datacenterId, vmId, ct)).Choices;
        }
        catch (ProxmoxApiException ex)
        {
            logger.LogInformation("Réseaux du nœud de la VM {VmId} illisibles, choix de la carte non contrôlé : {Message}", vmId, ex.Message);
            return [];
        }
    }

    /// <summary>SDN VNets of a datacenter and their subnets (choice of the network of a card).</summary>
    internal sealed record SdnNetworks(IReadOnlyList<NetworkVnet> Vnets, IReadOnlyList<NetworkVnetSubnet> Subnets);

    /// <summary>
    ///     SDN VNets and their subnets: an unreadable VNet list raises the error; with the subnets of a VNet unreadable, this VNet is still
    ///     offered without them (the others keep theirs).
    /// </summary>
    internal static async Task<SdnNetworks> ReadSdnAsync(Func<string, CancellationToken, Task<JsonElement>> get, string datacenterName, ILogger logger,
        CancellationToken ct)
    {
        var vnets = NetworkParsers.Vnets(await get("cluster/sdn/vnets", ct));
        var lists = await BoundedParallel.MapAsync(vnets, 16, async v =>
        {
            try
            {
                return NetworkParsers.Subnets(v.Name, await get($"cluster/sdn/vnets/{Uri.EscapeDataString(v.Name)}/subnets", ct));
            }
            catch (ProxmoxApiException ex)
            {
                logger.LogInformation("Sous-réseaux du VNet {Vnet} de {Datacenter} illisibles : {Message}", v.Name, datacenterName, ex.Message);
                return [];
            }
        }, ct);
        return new SdnNetworks(vnets, [.. lists.SelectMany(l => l)]);
    }

    public async Task<OperationResult> SetOsTypeAsync(string datacenterId, int vmId, string osType, AppUser user, CancellationToken ct)
    {
        if (!_OsTypes.Contains(osType))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Validation_OsType, osType));

        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Qemu)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_QemuOnly, context.DisplayName));

        return await ExecuteAsync(context, user, AuditActions.SetOsType, "", $"ostype={osType}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["ostype"] = osType }, ct), ct: ct);
    }

    public async Task<string?> MoveCloudInitToScsiAsync(string datacenterId, int vmId, string ideKey, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var config = GuestConfigParser.Parse(context.Guest.Type, raw);
        var drive = config.Disks.FirstOrDefault(d => d.Key == ideKey && d.IsCloudInit && ideKey.StartsWith("ide", StringComparison.Ordinal))
                    ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, ideKey));

        var slot = Enumerable.Range(0, 31).Select(i => $"scsi{i}").First(k => !raw.ContainsKey(k));
        var wasRunning = context.Guest.IsRunning;

        // 1. Clean shutdown (the drive switch is done cold, as in the script).
        if (wasRunning)
        {
            // Noted before the stop, like a restore: cut in the middle, Health still offers to start the VM.
            if (stops is not null)
                await stops.AddAsync(new Data.GuestStopRecord(datacenterId, vmId, context.Guest.Name, context.Guest.Node, ArmingService.CurrentJobId, time.GetUtcNow()), ct);
            string? upid = null;
            try
            {
                upid = (await PowerAsync(datacenterId, vmId, PowerAction.Shutdown, user, ct)).Upid;
            }
            catch (UnknownOutcomeException ex)
            {
                // Answer lost: the shutdown may be under way, its state tells.
                logger.LogWarning("Cloud-init de {Vm} : réponse perdue à son arrêt ({Message})", context.DisplayName, ex.Message);
            }
            catch (ApiException ex) when (ex.Code != ApiErrorCodes.ProxmoxUnreachable)
            {
                // Refused: wilco stopped nothing.
                await StopSettledAsync(datacenterId, vmId);
                throw;
            }

            // Task finished is not VM stopped: under HA, it only forwards the request. Never forced for a drive.
            if ((upid is not null && !TaskExitRules.ShutdownMayFollow(await tracker.WaitAsync(upid, ct))) || !await SeenStoppedAsync(context, ct))
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_CloudInit_ShutdownFailed, context.DisplayName));
        }

        // 2. IDE drive removed, recreated on the SCSI bus, on the same storage. From here to the restart, to the end even if the step is stopped:
        // the VM is not left off, nor without its drive.
        ct = CancellationToken.None;
        var putBack = false;
        try
        {
            await ExecuteAsync(context, user, AuditActions.CloudInitMigrate, "", $"{ideKey} → {slot} ({drive.Storage})", async client =>
            {
                await client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["delete"] = ideKey }, ct);
                try
                {
                    return await client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [slot] = $"{drive.Storage}:cloudinit" }, ct);
                }
                // New drive refused (an unknown outcome is not a refusal): the old one goes back where it was.
                catch (ProxmoxApiException ex) when (ex.Code != ApiErrorCodes.ProxmoxUnreachable)
                {
                    try
                    {
                        await client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [ideKey] = $"{drive.Storage}:cloudinit" }, ct);
                        putBack = true;
                    }
                    catch (ApiException back)
                    {
                        logger.LogWarning("Cloud-init de {Vm} : lecteur {Key} non remis ({Message})", context.DisplayName, ideKey, back.Message);
                    }

                    throw;
                }
            }, ct: ct);
        }
        catch (ApiException ex) when (wasRunning)
        {
            // Configuration refused after the shutdown (VM.Config.Cloudinit missing, storage full…): the VM is not left stopped.
            throw new ApiException(ex.Code, await RestartAfterFailureAsync(datacenterId, vmId, context.DisplayName, ex.Message, putBack, user), ex.StatusCode,
                ex.TechnicalDetails, ex.Context);
        }

        // 3. Restart if it was running; the drive is moved, a VM that stays off is said.
        if (!wasRunning)
            return null;
        var started = await StartStoppedGuestAsync(datacenterId, vmId, context.DisplayName, user, ct);
        return started.Running == true
            ? started.Upid
            : throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_CloudInit_MovedNotStarted, context.DisplayName, started.Said));
    }

    /// <summary>
    ///     Restart of a VM stopped for an operation whose configuration failed, even if the call is cancelled: failure message,
    ///     completed with what happened to the VM (seen running again, or start failed with its reason).
    /// </summary>
    private async Task<string> RestartAfterFailureAsync(string datacenterId, int vmId, string name, string failure, bool drivePutBack, AppUser user)
    {
        var outcome = (await StartStoppedGuestAsync(datacenterId, vmId, name, user, CancellationToken.None)).Said;
        return string.Format(CultureInfo.CurrentCulture, drivePutBack ? Messages.Error_CloudInit_DrivePutBack : Messages.Error_CloudInit_ConfigFailed, name, failure, outcome);
    }

    /// <summary>OS types accepted by Proxmox (qm set --ostype).</summary>
    private static readonly string[] _OsTypes = ["l26", "l24", "win11", "win10", "win8", "win7", "wvista", "w2k8", "w2k3", "wxp", "w2k", "solaris", "other"];

    public Task<ConsoleTicketDto> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, AppUser user, CancellationToken ct, long? aiConversation = null) =>
        OpenConsoleAsync(datacenterId, vmId, null, mode, user, ct, aiConversation);

    public Task<ConsoleTicketDto> OpenClientConsoleAsync(string datacenterId, int vmId, ClientDto client, AppUser user, CancellationToken ct) =>
        OpenConsoleAsync(datacenterId, vmId, client ?? throw new ArgumentNullException(nameof(client)), ConsoleMode.Vnc, user, ct);

    private async Task<ConsoleTicketDto> OpenConsoleAsync(string datacenterId, int vmId, ClientDto? client, ConsoleMode mode, AppUser user, CancellationToken ct,
        long? aiConversation = null)
    {
        // Node read again just now: a VM just started elsewhere by HA, or migrated, would have its console opened on the old
        // node (Proxmox waits 10 s, then "connection timed out"). The inventory caches stay intact.
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        PveVncProxy? proxy = null;
        var terminal = mode == ConsoleMode.Terminal;
        // Terminal of a VM: its first serial port ("qm terminal"); a container does not ask for one. Proxmox refuses a VM without a serial port.
        var form = terminal && context.Guest.Type == GuestType.Qemu ? new Dictionary<string, string?> { ["serial"] = "serial0" } : new Dictionary<string, string?>();
        if (!terminal)
            form["websocket"] = "1";
        var clientDetail = client is null ? null : $"client={client.Name} ({client.Code})";
        // Terminal ready: the command proposed by the AI will be typed there without Enter, noted with its conversation.
        var aiDetail = aiConversation is { } conversation ? string.Format(CultureInfo.CurrentCulture, Messages.AiCommand_Typed, conversation) : null;
        var detail = terminal ? string.Join(", ", new[] { clientDetail, "mode=terminal", aiDetail }.Where(d => d is not null)) : clientDetail;
        // Before vncproxy, which only waits a few seconds for the browser.
        var keyboard = terminal ? null : await ReadKeyboardAsync(context, ct);
        var opened = await ExecuteAsync(context, user, AuditActions.Console, "", detail, async writer =>
        {
            proxy = await writer.PostDataAsync<PveVncProxy>($"{context.Path}/{(terminal ? "termproxy" : "vncproxy")}", form, ct);
            // The vncproxy UPID lives for the duration of the session: it is not tracked like a task.
            return null;
        }, changesInventory: false, ct: ct);

        var session = consoles.Add(context.Datacenter.Id, context.Path, proxy!.Port, proxy.Ticket, user.Id, client?.Code, mode, terminal ? proxy.User ?? "" : "",
            opened.OperationNumber);
        return new ConsoleTicketDto
        {
            SessionId = session.Id, Password = terminal ? "" : proxy.Ticket, Mode = mode, VmId = context.Guest.VmId, Name = context.Guest.Name, Type = context.Guest.Type,
            Node = context.Guest.Node, ExpiresAt = session.ExpiresAt,
            OpenTimeoutSeconds = (int)Math.Max(1, settings.GetInteger(SecuritySettings.ConsoleSwitchSeconds)), Keyboard = keyboard
        };
    }

    /// <summary>Keyboard of the screen for "Paste": the option of the running VM, otherwise the one of the datacenter. Unreadable: the console opens all the same.</summary>
    private async Task<ConsoleKeyboard> ReadKeyboardAsync(GuestContext context, CancellationToken ct)
    {
        if (context.Guest.Type == GuestType.Lxc)
            return KeyboardLayouts.Of(GuestType.Lxc, null, false, null);
        var reader = clients.CreateReader(context.Datacenter);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_KeyboardLimit);
        var config = ReadAsync(async () => PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config?current=1", ct: limit.Token)));
        var options = ReadAsync(async () =>
        {
            var set = ClusterConfigParsers.Options(await reader.GetAsync<JsonElement>("cluster/options", ct: limit.Token)).Values;
            // Without Sys.Audit, Proxmox hides the keyboard of the datacenter and says nothing: not to be taken for "none set".
            return set.Keyboard is not null || (await TokenPrivileges.ReadAsync(reader, "/", limit.Token)).Contains("Sys.Audit") ? set : null;
        });
        await Task.WhenAll(config, options);
        return KeyboardLayouts.Of(context.Guest.Type, await config, await options is not null, (await options)?.Keyboard);

        async Task<T?> ReadAsync<T>(Func<Task<T?>> read) where T : class
        {
            try
            {
                return await read();
            }
            catch (Exception ex) when (ex is ApiException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                logger.LogWarning("Clavier de la console de {Vm} non lu ({Message})", context.Guest.VmId, ex.Message);
                return null;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------

    /// <summary>Clean shutdown in progress on the VM (cluster task list): "Force stop" will interrupt it (overrule-shutdown).</summary>
    private async Task<bool> ShutdownRunningAsync(GuestContext context, CancellationToken ct)
    {
        var id = context.Guest.VmId.ToString(CultureInfo.InvariantCulture);
        try
        {
            return (await clients.CreateReader(context.Datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct))
                .Any(t => t.Id == id && t.Upid is not null && GuestPowerRules.IsShutdownTask(TaskQueryService.ToDto(context.Datacenter, t) is { State: TaskState.Running } task ? task.Type : null));
        }
        catch (ApiException ex)
        {
            logger.LogDebug(ex, "Tâches de {VmId} illisibles : arrêt forcé sans overrule-shutdown", context.Guest.VmId);
            return false;
        }
    }

    /// <summary>
    ///     Refusal of an operation before any call to Proxmox (incompatible state, refused target): audited as a failure, like the failures of
    ///     Proxmox, then returned to be thrown by the caller.
    /// </summary>
    /// <summary>
    ///     A VM busy with a task (backup, migration, snapshot, disk move, clone, restore) refuses any write
    ///     until the end (409), like the page that greys them out: configuration lock, or task in progress in the cluster list (a
    ///     disk move sets no lock). Refusal audited.
    /// </summary>
    private async Task EnsureNotLockedAsync(GuestContext context, AppUser user, string auditAction, CancellationToken ct)
    {
        var id = context.Guest.VmId.ToString(CultureInfo.InvariantCulture);
        var reader = clients.CreateReader(context.Datacenter);
        // Lock read at the source: the cached inventory may not yet see that of a backup that just started (Proxmox
        // would then refuse "VM is locked"). Status unreadable: that of the inventory.
        var statusTask = ReadLockAsync(reader, context, ct);
        List<PveTaskListItem> tasks;
        try
        {
            tasks = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
        }
        catch (ApiException ex)
        {
            // Proxmox unreachable or failing even before the write: the action is audited as failed, like the other refusals.
            throw await RefusedAsync(context, user, auditAction, ex);
        }

        var running = tasks
            .Where(t => t.Id == id && t.Upid is not null)
            .Select(t => TaskQueryService.ToDto(context.Datacenter, t))
            .ToList();
        var (lockName, guestStatus) = await statusTask;
        // "Force stop" during a clean shutdown: it interrupts it (overrule-shutdown), without waiting.
        if (auditAction == AuditActions.FromPower(PowerAction.Stop) && GuestLockRules.OnlyShutdownRunning(lockName, running, guestStatus))
            return;
        if (GuestLockRules.Reason(lockName, running, guestStatus) is { } reason)
        {
            // Step of a job: it waits, in yellow, then resumes (nothing must prevent a tool from finishing its work).
            if (GuestLockWaiter.Step.Value is { } step)
            {
                await WaitInJobAsync(context, step, auditAction, ct);
                return;
            }

            // Request from a page (GuestLockWaiter): the operation will wait for the VM to be released, this is not a refusal.
            if (GuestLockWaiter.Waitable.Value)
                throw new GuestLockedException(reason);
            throw await RefusedAsync(context, user, auditAction, ApiException.InvalidState(reason));
        }
    }

    /// <summary>VM lock and state read at the source; unreadable: those of the inventory.</summary>
    private async Task<(string? Lock, string? Status)> ReadLockAsync(ProxmoxClient reader, GuestContext context, CancellationToken ct)
    {
        try
        {
            var status = await reader.GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
            return (status.Lock, status.Status ?? context.Guest.Status);
        }
        catch (ApiException ex)
        {
            logger.LogDebug(ex, "Statut de {VmId} illisible : verrou de l'inventaire", context.Guest.VmId);
            return (context.Guest.Lock, context.Guest.Status);
        }
    }

    private async Task<ApiException> RefusedAsync(GuestContext context, AppUser user, string auditAction, ApiException refusal)
    {
        await audit.LogAsync(user, auditAction, AuditEntityTypes.FromGuest(context.Guest.Type), context.Guest.VmId.ToString(CultureInfo.InvariantCulture),
            new AuditContext { EntityName = context.Guest.Name, Datacenter = context.Datacenter, Success = false, Details = refusal.Message });
        return refusal;
    }

    /// <summary>
    ///     The VM of an action. Its datacenter cannot be read: the action is audited as failed here, under the last name known of the VM. An unknown VM is
    ///     not an action.
    /// </summary>
    private async Task<GuestContext> FindForActionAsync(string datacenterId, int vmId, AppUser user, string auditAction, CancellationToken ct)
    {
        try
        {
            return await inventory.FindGuestAsync(datacenterId, vmId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode != StatusCodes.Status404NotFound)
        {
            await audit.LogAsync(user, auditAction, AuditEntityTypes.FromGuest(inventory.KnownGuestType(datacenterId, vmId) ?? GuestType.Qemu),
                vmId.ToString(CultureInfo.InvariantCulture), new AuditContext
                {
                    EntityName = inventory.KnownGuestName(datacenterId, vmId), Datacenter = await inventory.GetDatacenterAsync(datacenterId, ct), Success = false,
                    Details = ex.Message
                });
            throw;
        }
    }

    /// <summary>
    ///     Single point of passage for modifications: refusal if a task keeps the VM busy (except the console), write under arming veto,
    ///     audit (success and failure), tracking of the Proxmox task started, inventory invalidation.
    /// </summary>
    private async Task<OperationResult> ExecuteAsync(GuestContext context, AppUser user, string auditAction, string description, string? details,
        Func<ProxmoxClient, Task<string?>> operation, bool changesInventory = true, HaMigrationFollowUp? followUp = null, bool checkLock = true,
        CancellationToken ct = default)
    {
        // Console: always opened. Clone of a template: Proxmox runs several at once (the template is only read). Context without a node:
        // a deleted VM (its remains, RemoveLeftoverHaAsync), with no lock to read. Balloon given back by "Free the RAM" (checkLock false):
        // always attempted, even if a lock appeared in the meantime (the VM is never left with an inflated balloon).
        if (checkLock && auditAction != AuditActions.Console && !(auditAction == AuditActions.Clone && context.Guest.IsTemplate) && context.Guest.Node.Length > 0)
            await EnsureNotLockedAsync(context, user, auditAction, ct);

        var stopwatch = Stopwatch.StartNew();
        var entityType = AuditEntityTypes.FromGuest(context.Guest.Type);
        var entityId = context.Guest.VmId.ToString(CultureInfo.InvariantCulture);
        try
        {
            var upid = await operation(clients.CreateWriter(context.Datacenter, user));
            if (auditAction is AuditActions.Backup or AuditActions.Restore)
                backupLists.Invalidate(context.Datacenter.Id);
            if (changesInventory)
                inventory.Invalidate(context.Datacenter.Id);
            // Name, configuration, dynamic RAM, lock: Health reads again at once, without waiting for its own rereads.
            if (HealthRefreshRules.AfterGuestAction(auditAction))
                health?.Request(context.Datacenter.Id);

            var number = await audit.LogAsync(user, auditAction, entityType, entityId, new AuditContext
            {
                EntityName = context.Guest.Name, Datacenter = context.Datacenter, Duration = stopwatch.Elapsed, Details = details, Upid = upid
            });
            number = string.IsNullOrEmpty(number) ? null : number;

            if (upid is not null && upid.StartsWith("UPID:", StringComparison.Ordinal))
            {
                // Only a request to HA (hamigrate) calls the tracking of the real migration; a qmigrate task already is the migration.
                var haRequest = followUp is not null && Upid.TryParse(upid, out var parsed) && GuestSheetRules.IsHaRequest(parsed.Type) ? followUp : null;
                return new OperationResult
                {
                    Upid = upid, Task = await tracker.TrackAsync(context.Datacenter, upid, description, user, haRequest, number, context.Guest.Name), OperationNumber = number
                };
            }

            if (changesInventory)
            {
                await notifier.InventoryChangedAsync(context.Datacenter.Id);
                // Write without a task (config, resize): Proxmox shows the new value a bit later, a second reading picks it up.
                tracker.RefreshInventoryLater(context.Datacenter.Id);
            }

            return new OperationResult { OperationNumber = number };
        }
        catch (ApiException ex)
        {
            // Proxmox answered with a failure, the write may have been done partly: the inventory is read again, as after a success
            // (a refusal before writing, arming for instance, changed nothing).
            if (changesInventory && ex is ProxmoxApiException)
            {
                inventory.Invalidate(context.Datacenter.Id);
                await notifier.InventoryChangedAsync(context.Datacenter.Id);
            }

            // Lock set between its reading and the write (two actions at the same instant): the raw refusal of Proxmox ("VM is locked
            // (migrate)") becomes that of the application, which names the action in progress; a page request offers to add it next in line.
            var locked = ex is ProxmoxApiException && GuestLockRules.LockedByProxmox(ex.Message) is { } lockName ? GuestLockRules.Reason(lockName, []) : null;
            if (locked is not null && GuestLockWaiter.Waitable.Value)
                throw new GuestLockedException(locked);
            await audit.LogAsync(user, auditAction, entityType, entityId, new AuditContext
            {
                EntityName = context.Guest.Name,
                Datacenter = context.Datacenter,
                Success = false,
                Duration = stopwatch.Elapsed,
                Detail = AuditDetail.Failure(details, ex.Message)
            });
            if (locked is not null)
                throw ApiException.InvalidState(locked);
            throw;
        }
        catch (OperationCanceledException)
        {
            // Request cancelled (tab closed, timeout exceeded) after sending: the write may have gone, the action is audited as failed before
            // propagating the cancellation, and the inventory is read again.
            if (changesInventory)
                inventory.Invalidate(context.Datacenter.Id);
            await audit.LogAsync(user, auditAction, entityType, entityId, new AuditContext
            {
                EntityName = context.Guest.Name,
                Datacenter = context.Datacenter,
                Success = false,
                Duration = stopwatch.Elapsed,
                Detail = (details is null ? null : AuditDetail.Verbatim(details) + AuditDetail.Of(nameof(Messages.Words_Semicolon)))
                         + AuditDetail.Of(nameof(Messages.GuestOp_Audit_Canceled))
            });
            throw;
        }
    }

    private async Task<IReadOnlyList<SnapshotDto>> ReadSnapshotsAsync(GuestContext context, CancellationToken ct)
    {
        var snapshots = await clients.CreateReader(context.Datacenter).GetAsync<List<PveSnapshot>>($"{context.Path}/snapshot", ct: ct);
        var latest = SnapshotLastRules.LatestName(snapshots.Select(s => (s.Name, s.Parent, s.SnapTime is { } t ? DateTimeOffset.FromUnixTimeSeconds(t) : (DateTimeOffset?)null)));
        return snapshots
            .Where(s => s.Name != "current")
            .Select(s => new SnapshotDto
            {
                Name = s.Name,
                Description = TextRules.NullIfBlank(s.Description),
                Created = s.SnapTime is { } t ? DateTimeOffset.FromUnixTimeSeconds(t) : null,
                IncludesRam = s.VmState == 1,
                Parent = s.Parent,
                Latest = s.Name == latest
            })
            .OrderByDescending(s => s.Created)
            .ToList();
    }

    /// <summary>
    ///     The snapshot must exist, and be the one the person saw (<paramref name="created" />: when it was taken, null: nothing to compare), not another one
    ///     taken since under its name; that refusal is audited.
    /// </summary>
    private async Task<SnapshotDto> EnsureSnapshotShownAsync(GuestContext context, AppUser user, string auditAction, string snapshot,
        DateTimeOffset? created, CancellationToken ct)
    {
        var found = ProxmoxValidator.SnapshotName(snapshot) is null ? (await ReadSnapshotsAsync(context, ct)).FirstOrDefault(s => s.Name == snapshot) : null;
        if (found is null)
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Snapshot_NotFound, snapshot));
        if (created is not null && found.Created != created)
            throw await RefusedAsync(context, user, auditAction, ApiException.Conflict(Messages.Snapshot_Last_Changed));
        return found;
    }

    /// <summary>Irreversible action: the input must repeat the name (or the VMID) of the targeted VM.</summary>
    private static void EnsureConfirmed(GuestContext context, string? confirmName)
    {
        if (!ConfirmNameRules.MatchesGuest(confirmName, context.Guest.Name, context.Guest.VmId))
            throw ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_ConfirmName, context.Guest.Name));
    }

    private static async Task<IReadOnlyList<BackupStorageDto>> ReadBackupStoragesAsync(GuestContext context, ProxmoxClient reader,
        CancellationToken ct)
    {
        var storages = await reader.GetAsync<List<PveNodeStorage>>($"nodes/{context.Guest.Node}/storage",
            new Dictionary<string, string?> { ["content"] = "backup", ["enabled"] = "1" }, ct);
        return storages
            .Select(s => (Inactive: s.Active == 0, Dto: new BackupStorageDto
            {
                Storage = s.Storage, Type = s.Type ?? "", Shared = s.Shared == 1, Available = s.Avail ?? 0, Total = s.Total ?? 0
            }))
            .OrderBy(s => s.Inactive)
            .ThenByDescending(s => s.Dto.Available)
            .Select(s => s.Inactive ? s.Dto with { Active = false } : s.Dto)
            .ToList();
    }

    /// <summary>
    ///     Backup storages of the node, each with the limit of its retention, and storage of the scheduled task that covers the VM; each PBS
    ///     storage that writes to the same datastore as this task with another user carries the refusal alert. Unreadable tasks or configuration (rights): without them.
    /// </summary>
    private async Task<(IReadOnlyList<BackupStorageDto> Storages, string? Scheduled, IReadOnlyList<BackupStorageDto> Inactive)> ReadBackupTargetsAsync(
        GuestContext context, ProxmoxClient reader, CancellationToken ct)
    {
        var storagesTask = ReadBackupStoragesAsync(context, reader, ct);
        var jobsTask = ReadOrNullAsync<List<PveBackupJob>>("cluster/backup", null);
        var configsTask = ReadOrNullAsync<List<PveStorageConfig>>("storage", null);
        await Task.WhenAll(storagesTask, jobsTask, configsTask);
        // Inactive ones are never offered nor read, but the dialog shows them greyed out.
        var configs = await configsTask ?? [];
        var all = (await storagesTask).Select(s => s with { Limit = StoragePurgeRules.Limit(configs.FirstOrDefault(c => c.Storage == s.Storage)?.Retention) }).ToList();
        var storages = all.Where(s => s.Active).ToList();
        var inactive = all.Where(s => !s.Active).ToList();
        var job = BackupJobRules.Covering((await jobsTask ?? []).Select(j => j.ToInfo()), context.Guest.VmId, context.Guest.Node, context.Guest.Pool);
        if (job?.Storage is not { } scheduled)
            return (storages, null, inactive);

        var targets = configs.Where(c => c.Type == "pbs")
            .ToDictionary(c => c.Storage, c => new PbsStorageTarget(c.Storage, c.Server, c.Datastore, c.Namespace, c.Username?.Trim()), StringComparer.Ordinal);
        if (!targets.TryGetValue(scheduled, out var jobTarget))
            return (storages, scheduled, inactive);
        return (storages.Select(s => targets.TryGetValue(s.Storage, out var t) && BackupJobRules.OwnerWarning(t, jobTarget) is { } warning
            ? s with { OwnerWarning = warning }
            : s).ToList(), scheduled, inactive);

        async Task<T?> ReadOrNullAsync<T>(string path, Dictionary<string, string?>? query) where T : class
        {
            try
            {
                return await reader.GetAsync<T>(path, query, ct);
            }
            catch (ApiException ex)
            {
                logger.LogInformation("{Path} de {Datacenter} illisible : {Message}", path, context.Datacenter.Name, ex.Message);
                return null;
            }
        }
    }

    private async Task<IReadOnlyList<StorageSummary>> ReadDiskStoragesAsync(GuestContext context, CancellationToken ct)
    {
        var content = context.Guest.Type == GuestType.Lxc ? "rootdir" : "images";
        return (await inventory.GetStoragesAsync(context.Datacenter, ct))
            .Where(s => s.Node == context.Guest.Node && s.Active && s.Accepts(content))
            .OrderByDescending(s => s.Total - s.Used)
            .ToList();
    }

    /// <summary>Short timeout: a missing or stuck QEMU agent must not slow down the opening of the page.</summary>
    private TimeSpan AgentTimeout => settings.AgentTimeout();

    private async Task<IReadOnlyList<GuestIpAddress>> ReadIpAddressesAsync(GuestContext context, ProxmoxClient reader, GuestConfig config, CancellationToken ct)
    {
        var declared = GuestIpParser.AddressesFromConfig(config.Networks);
        try
        {
            if (context.Guest.Type == GuestType.Lxc)
            {
                var live = GuestIpParser.AddressesFromLxc(await reader.GetAsync<JsonElement>($"{context.Path}/interfaces", null, AgentTimeout, ct));
                return live.Count > 0 ? live : declared;
            }

            if (config.Agent != true || _AgentSilence.IsSilent(context.Datacenter.Id, context.Guest.VmId))
                return [];
            var addresses = GuestIpParser.AddressesFromAgent(await reader.GetAsync<JsonElement>($"{context.Path}/agent/network-get-interfaces", null, AgentTimeout, ct));
            _AgentSilence.MarkAnswered(context.Datacenter.Id, context.Guest.VmId);
            return addresses;
        }
        catch (ProxmoxApiException ex)
        {
            if (AgentSilence.IsTimeout(ex))
                _AgentSilence.MarkSilent(context.Datacenter.Id, context.Guest.VmId, AgentTimeout);
            // Agent not started, VM.GuestAgent.Audit right missing…: the page is shown without an address.
            logger.LogDebug("Adresses IP de {Guest} illisibles : {Message}", context.DisplayName, ex.Message);
            return declared;
        }
    }

    private static string? VerificationState(JsonElement? verification) =>
        verification is { ValueKind: JsonValueKind.Object } v && v.TryGetProperty("state", out var state) ? PveJson.Text(state) : null;

    /// <summary>
    ///     Proxmox web console, on the entry URL that answers (a fallback URL when the main one is down). Entry on a
    ///     node outside the caller's scope: on the address of the VM's node, otherwise no link.
    /// </summary>
    private async Task<string?> ConsoleUrlAsync(GuestContext context, CancellationToken ct)
    {
        var url = clients.CreateReader(context.Datacenter).ActiveUrl;
        var mask = await services.GetRequiredService<IInfraScope>().TextMaskAsync(context.Datacenter.Id, ct);
        var ip = mask.Names(url) ? (await inventory.GetNodesAsync(context.Datacenter, ct)).FirstOrDefault(n => n.Name == context.Guest.Node)?.Ip : null;
        return NodeMemberRules.ConsoleEntry(url, mask, ip) is { } entry
            ? WebLinks.Console(entry, context.Guest.Type, context.Guest.VmId, context.Guest.Name, context.Guest.Node)
            : null;
    }

    private static string PowerDescription(PowerAction action, string guestName) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Task_Power, ActionWords.Of(action), guestName);

    /// <summary>Configuration of a backup (vzdump/extractconfig); null if unreadable.</summary>
    private async Task<string?> BackupConfigTextAsync(Data.DatacenterRecord datacenter, string node, string volId, CancellationToken ct)
    {
        try
        {
            var text = await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volId }, ct);
            return text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Restauration de {Volume} : configuration illisible ({Message}), cartes réseau laissées telles quelles", volId, ex.Message);
            return null;
        }
    }
}

/// <summary>
///     Around a restore to a new machine: steps before (temporary storage without a key) and after (its removal,
///     always), which make it a job; <see cref="CleanHalf" />: the number was free at launch, a machine left half done after
///     the task failure ("create" lock) is deleted (unlocked by the SSH key, then deleted under the veto, audited).
/// </summary>
public sealed record RestoreExtras(IReadOnlyList<JobStep> Before, IReadOnlyList<JobStep> After, bool CleanHalf)
{
    /// <summary>The restore goes through a job even when its turn has come (steps before or after).</summary>
    public bool NeedsJob => Before.Count > 0 || After.Count > 0;
}
