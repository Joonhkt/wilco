using Entities.Models;

namespace Entities.Interfaces;

/// <summary>
///     wilco API client, used by the Blazor front end.
///     Never throws a network exception: any error comes back as a failed <see cref="ApiResponse{T}" />
///     (except cancellation requested by the caller).
/// </summary>
public partial interface IProxmoxApiClient
{
    // --- Datacenters ---
    Task<ApiResponse<IReadOnlyList<DatacenterDto>>> GetDatacentersAsync(CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> GetDatacenterAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> CreateDatacenterAsync(DatacenterUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> UpdateDatacenterAsync(string id, DatacenterUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteDatacenterAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> AllowAutomaticTasksAsync(EndpointKind kind, string id, CancellationToken ct = default);
    Task<ApiResponse<ConnectionTestResult>> TestConnectionAsync(ConnectionTestRequest request, CancellationToken ct = default);

    /// <summary>"wilco creates the token" in the "New datacenter" wizard.</summary>
    Task<ApiResponse<TokenBootstrapResult>> BootstrapTokenAsync(TokenBootstrapRequest request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> DisarmAsync(string datacenterId, CancellationToken ct = default);

    // --- Inventaire ---
    Task<ApiResponse<DashboardDto>> GetDashboardAsync(string? datacenterId = null, bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<DatacenterOverviewDto>> GetDatacenterOverviewAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>IP addresses of the datacenter's visible VMs (last reading of the Network report, done in the background): inventory search.</summary>
    Task<ApiResponse<IReadOnlyList<GuestIpsDto>>> GetGuestIpsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>SDN VNets of the datacenter's visible VMs (last reading of the Network report, done in the background): inventory VNet filter.</summary>
    Task<ApiResponse<IReadOnlyList<GuestVnetsDto>>> GetGuestVnetsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>
    ///     VMs of the datacenter without a QEMU agent (last reading of the Network report, done in the background): "Without QEMU agent" filter
    ///     of the inventory.
    /// </summary>
    Task<ApiResponse<IReadOnlyList<GuestAgentGapDto>>> GetGuestAgentGapsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>"Guest agent" tool: QEMU VMs of the datacenter without a responding agent, from the Network report (read if it never was, read again with <paramref name="refresh" />).</summary>
    Task<ApiResponse<GuestAgentTriageDto>> GetGuestAgentTriageAsync(string datacenterId, bool refresh = false, CancellationToken ct = default);

    /// <summary>VMs that left their node because of a maintenance and have not been brought back yet (page badge, "Evacuated" tile).</summary>
    Task<ApiResponse<IReadOnlyList<EvacuatedGuestDto>>> GetEvacuatedGuestsAsync(string datacenterId, CancellationToken ct = default);

    // --- VM / CT ---
    Task<ApiResponse<GuestDetailDto>> GetGuestAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>IP addresses read by the QEMU agent (IP card of the page), separately from the page.</summary>
    Task<ApiResponse<IReadOnlyList<GuestIpAddress>>> GetGuestAddressesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>File systems seen by the guest agent: space actually used.</summary>
    Task<ApiResponse<IReadOnlyList<GuestFileSystemDto>>> GetGuestFileSystemsAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<RrdPoint>>> GetGuestRrdAsync(string datacenterId, int vmId, string timeframe, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, CancellationToken ct = default);

    /// <summary>"Shut down" with its timeout and its forced stop.</summary>
    Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? shutdown, CancellationToken ct = default);

    /// <summary>"Retry": the same action started again from the failed operation <paramref name="retryOf" />, recorded in the audit.</summary>
    Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? shutdown, string? retryOf, CancellationToken ct = default);
    Task<ApiResponse<BulkPowerResult>> BulkPowerAsync(BulkPowerRequest request, CancellationToken ct = default);

    /// <summary>Bulk action from the inventory (VMs of a datacenter): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> BulkPowerJobAsync(BulkPowerRequest request, CancellationToken ct = default);

    /// <summary>Bulk HA from the inventory (VMs of a datacenter): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> BulkHaJobAsync(BulkHaRequest request, CancellationToken ct = default);

    /// <summary>Bulk snapshot from the inventory (VMs of a datacenter): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> BulkSnapshotJobAsync(BulkSnapshotRequest request, CancellationToken ct = default);

    /// <summary>Last snapshot of each ticked VM of a datacenter (Snapshot ▾ menu, bulk bar): those that have one, those left aside.</summary>
    Task<ApiResponse<BulkSnapshotLastPlanDto>> GetSnapshotLastPlanAsync(BulkSnapshotLastRequest request, CancellationToken ct = default);

    /// <summary>Roll back to the last snapshot of each one, and/or delete it: one job, one subtask per VM (route chosen by <see cref="BulkSnapshotLastRequest.Action" />).</summary>
    Task<ApiResponse<JobDto>> BulkSnapshotLastJobAsync(BulkSnapshotLastRequest request, CancellationToken ct = default);

    /// <summary>Bulk migration: one job (one step per VM).</summary>
    Task<ApiResponse<JobDto>> BulkMigrateAsync(BulkMigrateRequest request, CancellationToken ct = default);

    /// <summary>Plan of a bulk migration ("Migrate…" window of the inventory).</summary>
    Task<ApiResponse<BulkMigrationPlanDto>> GetBulkMigrationPlanAsync(BulkMigrationPlanRequest request, CancellationToken ct = default);
    Task<ApiResponse<BulkPowerResult>> BulkBackupAsync(BulkBackupRequest request, CancellationToken ct = default);
    Task<ApiResponse<BulkPowerResult>> BulkHaAsync(BulkHaRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> UpdateConfigAsync(string datacenterId, int vmId, GuestConfigUpdateRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> SetOnbootAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default);

    /// <summary>Network card targeted by "Plug back in" / "Unplug": its state, its addresses and the running machines that already declare them (read-only).</summary>
    Task<ApiResponse<GuestNicLinkDto>> GetNicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct = default);

    /// <summary>Network card plugged back in or unplugged (<c>link_down</c> of netN, the rest of the line kept).</summary>
    Task<ApiResponse<OperationResult>> SetNicLinkAsync(string datacenterId, int vmId, string key, bool connected, CancellationToken ct = default);

    /// <summary>"Reduce RAM" of a node (Health): running VMs, RAM used over 30 days and suggested RAM.</summary>
    Task<ApiResponse<RamReductionDto>> GetRamReductionAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>RAM reduced on several VMs (Health), result VM by VM; "RestartNow" reboots the VMs so that the RAM counts right away.</summary>
    Task<ApiResponse<BulkPowerResult>> BulkReduceMemoryAsync(BulkMemoryRequest request, CancellationToken ct = default);

    /// <summary>VMs that read and write the most on a node, over the last hour (Health, I/O wait).</summary>
    Task<ApiResponse<NodeIoLoadDto>> GetNodeIoLoadAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>I/O limits of each disk of a VM, with the suggestion.</summary>
    Task<ApiResponse<GuestIoLimitsDto>> GetIoLimitsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Sets or removes the I/O limits of a VM's disks, live.</summary>
    Task<ApiResponse<OperationResult>> SetIoLimitsAsync(string datacenterId, int vmId, GuestIoLimitsRequest request, CancellationToken ct = default);

    /// <summary>Proxmox protection of the VM set or removed (page).</summary>
    Task<ApiResponse<OperationResult>> SetProtectionAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default);

    /// <summary>Stopped VM converted to a template (page, ⋯ menu), name retyped.</summary>
    Task<ApiResponse<OperationResult>> ConvertToTemplateAsync(string datacenterId, int vmId, string confirmName, CancellationToken ct = default);

    /// <summary>Bulk protection from the inventory (VMs of a datacenter): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> BulkProtectionJobAsync(BulkProtectionRequest request, CancellationToken ct = default);

    /// <summary>Enable the guest agent of a datacenter's VMs ("Guest agent" tool): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> BulkAgentJobAsync(BulkAgentRequest request, CancellationToken ct = default);

    /// <summary>Among these ticked VMs, those whose protection is set (read-only).</summary>
    Task<ApiResponse<IReadOnlyList<GuestTarget>>> GetProtectedGuestsAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct = default);

    /// <summary>VNC console: session to attach over WebSocket (/console/ws/{session}) within 60 s.</summary>
    Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>VNC console or terminal (guest termproxy): same session to attach on /console/ws/{session}.</summary>
    Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, CancellationToken ct = default);

    /// <summary>Ready terminal: the conversation whose command will be typed without Enter, recorded in the audit.</summary>
    Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, long? aiConversation, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<SnapshotDto>>> GetSnapshotsAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> CreateSnapshotAsync(string datacenterId, int vmId, SnapshotCreateRequest request, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> RollbackSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotRollbackRequest request,
        CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> DeleteSnapshotAsync(string datacenterId, int vmId, string snapshot, string confirmName, DateTimeOffset? created,
        CancellationToken ct = default);

    Task<ApiResponse<GuestBackupsDto>> GetBackupsAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> BackupAsync(string datacenterId, int vmId, BackupRequest request, CancellationToken ct = default);

    /// <summary>Restores a backup over the VM (overwritten: stopped, name retyped).</summary>
    Task<ApiResponse<OperationResult>> RestoreBackupAsync(string datacenterId, int vmId, RestoreRequest request, CancellationToken ct = default);
    Task<ApiResponse<MigrationPlanDto>> GetMigrationPlanAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Target nodes of a bulk migration ("VM migration" function on at least one of the VMs).</summary>
    Task<ApiResponse<IReadOnlyList<MigrationTargetNodeDto>>> GetBulkMigrationTargetsAsync(string datacenterId, IReadOnlyList<int> vmIds,
        CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> MigrateAsync(string datacenterId, int vmId, MigrateRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<StorageSummary>>> GetDiskTargetStoragesAsync(string datacenterId, int vmId, string? use = null, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> MoveDiskAsync(string datacenterId, int vmId, MoveDiskRequest request, CancellationToken ct = default);

    /// <summary>Moves several disks: one job, one move per disk, one after the other.</summary>
    Task<ApiResponse<JobDto>> MoveDisksAsync(string datacenterId, int vmId, MoveDisksRequest request, CancellationToken ct = default);

    /// <summary>Choices of the "Clone" window.</summary>
    Task<ApiResponse<CloneOptionsDto>> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Clones the VM (VM page, "Clone").</summary>
    Task<ApiResponse<OperationResult>> CloneAsync(string datacenterId, int vmId, CloneRequest request, CancellationToken ct = default);

    /// <summary>Adds a new disk to the VM (VM page, "Add a disk").</summary>
    Task<ApiResponse<OperationResult>> AddNetworkAsync(string datacenterId, int vmId, AddNetworkRequest request, CancellationToken ct = default);

    /// <summary>Edit an existing network card.</summary>
    /// <summary>Run a scheduled backup right away.</summary>
    Task<ApiResponse<BackupJobsDto>> RunBackupJobAsync(string datacenterId, string id, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> UpdateNetworkAsync(string datacenterId, int vmId, string key, UpdateNetworkRequest request, CancellationToken ct = default);

    /// <summary>Remove a network card; <paramref name="mac" />: that of the card shown, refused if another one took the key.</summary>
    Task<ApiResponse<OperationResult>> RemoveNetworkAsync(string datacenterId, int vmId, string key, string? mac, CancellationToken ct = default);

    /// <summary>Options of a container: swap, DNS, domain, IPv6, features, console.</summary>
    Task<ApiResponse<OperationResult>> UpdateContainerOptionsAsync(string datacenterId, int vmId, UpdateContainerOptionsRequest request, CancellationToken ct = default);

    /// <summary>New mount point of a container.</summary>
    Task<ApiResponse<OperationResult>> AddMountPointAsync(string datacenterId, int vmId, AddMountPointRequest request, CancellationToken ct = default);

    /// <summary>Privileged ↔ unprivileged conversion of a container: backup, restore, check, switchover.</summary>
    Task<ApiResponse<OperationResult>> ConvertContainerAsync(string datacenterId, int vmId, ConvertContainerRequest request, CancellationToken ct = default);

    /// <summary>Password of a VM account changed through the QEMU agent.</summary>
    Task<ApiResponse<OperationResult>> SetGuestUserPasswordAsync(string datacenterId, int vmId, GuestPasswordRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> RemoveDiskAsync(string datacenterId, int vmId, RemoveDiskRequest request, CancellationToken ct = default);

    /// <summary>Edit an existing disk.</summary>
    Task<ApiResponse<OperationResult>> UpdateDiskAsync(string datacenterId, int vmId, UpdateDiskRequest request, CancellationToken ct = default);

    /// <summary>Detach a disk without deleting its volume.</summary>
    Task<ApiResponse<OperationResult>> DetachDiskAsync(string datacenterId, int vmId, DetachDiskRequest request, CancellationToken ct = default);

    /// <summary>Attach an unused volume.</summary>
    Task<ApiResponse<OperationResult>> AttachDiskAsync(string datacenterId, int vmId, AttachDiskRequest request, CancellationToken ct = default);

    /// <summary>Startup order of the VM.</summary>
    Task<ApiResponse<OperationResult>> SetBootOrderAsync(string datacenterId, int vmId, BootOrderRequest request, CancellationToken ct = default);

    /// <summary>Add a cloud-init drive.</summary>
    Task<ApiResponse<OperationResult>> AddCloudInitDriveAsync(string datacenterId, int vmId, AddCloudInitDriveRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> AddDiskAsync(string datacenterId, int vmId, AddDiskRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> MigrateAndMoveDisksAsync(string datacenterId, int vmId, MigrateRequest request, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> SetHaAsync(string datacenterId, int vmId, HaRequest request, CancellationToken ct = default);

    // job: running job in which a step suggested the repair, under that job's arming; null from the VM page or Health.
    Task<ApiResponse<OperationResult>> RepairHaAsync(string datacenterId, int vmId, string? job = null, CancellationToken ct = default);
    /// <summary>Repairs an HA service in error: resource removed then put back with the same options, the VM is not stopped.</summary>
    Task<ApiResponse<OperationResult>> RemoveHaAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<TaskDto>>> GetGuestTasksAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Numbered operations of the VM ("…" › Operations), most recent first.</summary>
    Task<ApiResponse<IReadOnlyList<AuditEntryDto>>> GetGuestOperationsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Last successful deletion of a VM (page of a deleted VM); null if the log has none.</summary>
    Task<ApiResponse<GuestDeletionDto?>> GetGuestDeletionAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Networks offered to the VM's cards (Resources window): SDN VNets of the datacenter, bridges of its node.</summary>
    Task<ApiResponse<GuestNetworkChoicesDto>> GetGuestNetworkChoicesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>HA groups of the datacenter offered in the VM's HA window (empty without groups, or under PVE 9 without groups).</summary>
    Task<ApiResponse<IReadOnlyList<HaGroupDto>>> GetHaGroupsAsync(string datacenterId, int vmId, CancellationToken ct = default);

    // --- Taches ---
    Task<ApiResponse<IReadOnlyList<TaskDto>>> GetTasksAsync(string? datacenterId = null, CancellationToken ct = default);
    Task<ApiResponse<int>> GetTaskFailuresAsync(int hours, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<TaskDto>>> GetTrackedTasksAsync(CancellationToken ct = default);
    Task<ApiResponse<TaskLogDto>> GetTaskLogAsync(string datacenterId, string upid, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> StopTaskAsync(string datacenterId, string upid, CancellationToken ct = default);

    /// <summary>Follows a running task started outside the application: it joins "My tasks".</summary>
    Task<ApiResponse<TaskDto>> FollowTaskAsync(string datacenterId, string upid, CancellationToken ct = default);

    // --- Serveurs PBS ---
    Task<ApiResponse<IReadOnlyList<DatacenterDto>>> GetPbsServersAsync(CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> GetPbsServerAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> CreatePbsServerAsync(DatacenterUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<DatacenterDto>> UpdatePbsServerAsync(string id, DatacenterUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeletePbsServerAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<ConnectionTestResult>> TestPbsConnectionAsync(ConnectionTestRequest request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> DisarmPbsAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<PbsOverviewDto>>> GetPbsOverviewsAsync(bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<PbsOverviewDto>> GetPbsOverviewAsync(string id, bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<TaskDto>>> GetPbsTasksAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> PbsGarbageCollectAsync(string id, string store, CancellationToken ct = default);

    /// <summary>What "Delete…" would delete: each VM, what prevents it, its PBS backups.</summary>
    Task<ApiResponse<GuestDeletePlanDto>> GetGuestDeletePlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct = default);

    /// <summary>Deletes stopped VMs (one job) and, optionally, their PBS backups.</summary>
    Task<ApiResponse<JobDto>> DeleteGuestsAsync(GuestDeleteRequest request, CancellationToken ct = default);

    /// <summary>Operation on ticked groups of a PBS datastore (one job).</summary>
    Task<ApiResponse<JobDto>> RunPbsGroupsAsync(string id, string store, PbsGroupsRequest request, CancellationToken ct = default);

    /// <summary>Operation on a backup of a PBS group (delete, protect, note).</summary>
    Task<ApiResponse<OperationResult>> RunPbsSnapshotAsync(string id, string store, PbsSnapshotRequest request, CancellationToken ct = default);

    /// <summary>Runs right away the scheduled prunes of a PBS datastore.</summary>
    Task<ApiResponse<OperationResult>> PrunePbsAsync(string id, string store, CancellationToken ct = default);
    Task<ApiResponse<PbsPruneSimulationDto>> SimulatePrunePbsAsync(string id, string store, CancellationToken ct = default);

    /// <summary>PBS entries of the Ctrl+K palette (storages, groups).</summary>
    Task<ApiResponse<IReadOnlyList<PbsSearchItemDto>>> SearchPbsAsync(CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> PbsVerifyAsync(string id, string store, PbsDatastoreActionRequest request, CancellationToken ct = default);

    // --- Tools (scripts) and jobs ---
    Task<ApiResponse<ToolPreviewDto>> PreviewToolAsync(string datacenterId, string tool, string? choice, bool option, bool haMaintenance = false,
        CancellationToken ct = default);
    Task<ApiResponse<JobDto>> ApplyToolAsync(string datacenterId, string tool, ToolApplyRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<JobDto>>> GetJobsAsync(CancellationToken ct = default);
    Task<ApiResponse<JobDto>> GetJobAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<bool>> CancelJobAsync(string id, CancellationToken ct = default);

    // --- Rapports ---
    Task<ApiResponse<HealthReportDto>> GetHealthAsync(bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<CapacityReportDto>> GetCapacityAsync(string datacenterId, bool refresh = false, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<NodeUpdatesDto>>> GetUpdatesAsync(string datacenterId, bool refresh = false, CancellationToken ct = default);

    /// <summary>Reports home: one tile per report, from the last background readings.</summary>
    Task<ApiResponse<ReportsSummaryDto>> GetReportsSummaryAsync(CancellationToken ct = default);

    /// <summary>"Read now" of DR capacity ("pra") or Updates ("updates"): one job, returned finished (failure per step).</summary>
    Task<ApiResponse<JobDto>> RefreshReportAsync(string report, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> RefreshUpdatesAsync(string datacenterId, string node, CancellationToken ct = default);

    // --- Droits ---
    Task<ApiResponse<EffectiveAccessDto>> GetMyAccessAsync(CancellationToken ct = default);
    Task<ApiResponse<EffectiveAccessDto>> GetAccessAsync(string principal, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<UserDto>>> GetUsersAsync(CancellationToken ct = default);
    Task<ApiResponse<UserDto>> UpdateUserAsync(string id, UserUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteUserAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<GroupDto>>> GetGroupsAsync(CancellationToken ct = default);
    Task<ApiResponse<GroupDto>> CreateGroupAsync(GroupUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<GroupDto>> UpdateGroupAsync(string id, GroupUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<GroupDto>> SetGroupMembersAsync(string id, GroupMembersRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteGroupAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<AssignmentDto>>> GetAssignmentsAsync(CancellationToken ct = default);
    Task<ApiResponse<AssignmentDto>> GrantAsync(AssignmentRequest request, CancellationToken ct = default);
    /// <summary>Removes an assignment; an admin role produces a request to be confirmed by another admin (Pending).</summary>
    Task<ApiResponse<RevokeResultDto>> RevokeAsync(long id, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<AdminRevocationDto>>> GetAdminRevocationsAsync(CancellationToken ct = default);
    Task<ApiResponse<AdminRevocationDto>> DecideAdminRevocationAsync(string id, bool confirm, ArmRequest? code = null, CancellationToken ct = default);

    /// <summary>4-digit code to copy to accept an access request (granting admin); <c>Required = false</c>: no code.</summary>
    Task<ApiResponse<ArmingChallengeDto>> GetAdminRevocationCodeAsync(string id, CancellationToken ct = default);

    /// <summary>Cancels one's own pending request.</summary>
    Task<ApiResponse<AdminRevocationDto>> CancelAdminRevocationAsync(string id, CancellationToken ct = default);

    /// <summary>Request from a link received by mail (token sent in the body).</summary>
    Task<ApiResponse<AdminRevocationDto>> GetAdminRevocationLinkAsync(string token, CancellationToken ct = default);

    Task<ApiResponse<AdminRevocationDto>> DecideAdminRevocationLinkAsync(string token, bool confirm, ArmRequest? code = null, CancellationToken ct = default);

    // --- Labo ---
    Task<ApiResponse<AccueilLaboDto>> GetAccueilLaboAsync(CancellationToken ct = default);

    /// <summary>Actual names of the VMs of a new environment (names already taken included).</summary>
    Task<ApiResponse<IReadOnlyList<string>>> GetLaboVmNamesAsync(string name, int count, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> GetLaboEnvironmentAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> CreateLaboEnvironmentAsync(LaboCreateRequest request, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboPowerAsync(string id, LaboPowerAction action, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboResetAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboPromoteAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboCreateSnapshotAsync(string id, string name, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboRestoreSnapshotAsync(string id, string name, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboDeleteSnapshotAsync(string id, string name, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboExtendAsync(string id, int? days = null, CancellationToken ct = default);
    Task<ApiResponse<NotificationSilenceDto>> GetNotificationSilenceAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<NotificationSilenceDto>> SetNotificationSilenceAsync(string datacenterId, NotificationSilenceRequest request, CancellationToken ct = default);
    Task<ApiResponse<NotificationSilenceDto>> ClearNotificationSilenceAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboSetNoteAsync(string id, LaboNoteRequest request, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboSetOptionsAsync(string id, LaboOptionsRequest request, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> LaboSkipShutdownAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboEnvironmentDto>> DeleteLaboEnvironmentAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboCredentialsDto>> GetLaboCredentialsAsync(string id, int vmId, CancellationToken ct = default);
    Task<ApiResponse<string>> GetLaboRdpAsync(string id, int vmId, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> GetLaboArmingAsync(CancellationToken ct = default);
    Task<ApiResponse<JobDto?>> GetLaboJobAsync(string id, CancellationToken ct = default);
    Task<ApiResponse<LaboSettingsDto>> GetLaboSettingsAsync(CancellationToken ct = default);
    Task<ApiResponse<LaboSettingsDto>> SaveLaboSettingsAsync(LaboSettingsDto settings, CancellationToken ct = default);
    Task<ApiResponse<bool>> RemoveLaboTemplateAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<LaboModelDto>> SaveLaboModelAsync(long? id, LaboModelRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteLaboModelAsync(long id, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<LaboQuotaDto>>> GetLaboQuotasAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<LaboQuotaDto>>> SaveLaboQuotasAsync(IReadOnlyList<LaboQuotaDto> quotas, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<LaboEnvironmentDto>>> GetAllLaboEnvironmentsAsync(CancellationToken ct = default);

    // --- Audit ---
    Task<ApiResponse<AuditPage>> GetAuditAsync(AuditQuery query, CancellationToken ct = default);

    /// <summary>Datacenters and PBS servers present in the audit log (choices of the Datacenter filter, with read access to the audit alone).</summary>
    Task<ApiResponse<IReadOnlyList<AuditDatacenterDto>>> GetAuditDatacentersAsync(CancellationToken ct = default);

    /// <summary>Log summary for the Administration page (recent entries, denied accesses, latest changes).</summary>
    Task<ApiResponse<AuditSummaryDto>> GetAuditSummaryAsync(CancellationToken ct = default);

    /// <summary>CSV export of the log (same filters, no pagination).</summary>
    /// <summary>CSV export of the log, and the cap if it is reached (only the most recent entries are in the file).</summary>
    Task<ApiResponse<AuditExportDto>> ExportAuditCsvAsync(AuditQuery query, CancellationToken ct = default);
}
