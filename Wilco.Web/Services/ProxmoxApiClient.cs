using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     HTTP client of the API. All requests go through <see cref="SendApiAsync{T}" />: never a network exception,
///     the error comes back as an <see cref="ApiResponse{T}" /> (TRANSPORT_ERROR with details), except for a requested cancellation.
/// </summary>
public sealed partial class ProxmoxApiClient(HttpClient http, IConfiguration config, ViewAsState viewAs, IServiceProvider? services = null) : IProxmoxApiClient
{
    /// <summary>Header read by the API to evaluate the request with another person's rights (admin, read-only).</summary>
    internal const string ViewAsHeader = "X-Wilco-View-As";

    private static readonly JsonSerializerOptions _PostOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, WriteIndented = false
    };

    private static readonly JsonSerializerOptions _ReadOptions = new(JsonSerializerDefaults.Web);

    private readonly string _BaseUrl = ApiBase.Of(config);

    // --- Datacenters ---

    public async Task<ApiResponse<IReadOnlyList<DatacenterDto>>> GetDatacentersAsync(CancellationToken ct = default)
    {
        var response = await GetAsync<IReadOnlyList<DatacenterDto>>("/datacenters", ct);
        // Address names of the screen links: "/datacenters/dc-a" instead of the identifier; list of the person's scope.
        if (response.Data is { } list)
            RouteNames.Remember(EndpointKind.Pve, list.Select(d => (d.Id, d.Name)), complete: false);
        return response;
    }

    public Task<ApiResponse<DatacenterDto>> GetDatacenterAsync(string id, CancellationToken ct = default) =>
        GetAsync<DatacenterDto>($"/datacenters/{E(id)}", ct);

    public Task<ApiResponse<DatacenterDto>> CreateDatacenterAsync(DatacenterUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<DatacenterDto>("/datacenters", request, ct);

    public Task<ApiResponse<DatacenterDto>> UpdateDatacenterAsync(string id, DatacenterUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<DatacenterDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteDatacenterAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/datacenters/{E(id)}"), ct), ct);

    public Task<ApiResponse<DatacenterDto>> AllowAutomaticTasksAsync(EndpointKind kind, string id, CancellationToken ct = default) =>
        PostAsync<DatacenterDto>($"/{(kind == EndpointKind.Pbs ? "pbs" : "datacenters")}/{E(id)}/automatic-tasks", new { }, ct);

    public Task<ApiResponse<ConnectionTestResult>> TestConnectionAsync(ConnectionTestRequest request, CancellationToken ct = default) =>
        PostAsync<ConnectionTestResult>("/datacenters/test", request, ct);

    public Task<ApiResponse<TokenBootstrapResult>> BootstrapTokenAsync(TokenBootstrapRequest request, CancellationToken ct = default) =>
        PostAsync<TokenBootstrapResult>("/datacenters/token-bootstrap", request, ct);

    public Task<ApiResponse<ArmingStatusDto>> DisarmAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<ArmingStatusDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/arming"), ct), ct);

    // --- Inventaire ---

    public Task<ApiResponse<DashboardDto>> GetDashboardAsync(string? datacenterId = null, bool refresh = false, CancellationToken ct = default)
    {
        List<string> query = [];
        if (!string.IsNullOrEmpty(datacenterId))
            query.Add($"datacenterId={E(datacenterId)}");
        if (refresh)
            query.Add("refresh=true");
        return GetAsync<DashboardDto>(query.Count == 0 ? "/dashboard" : "/dashboard?" + string.Join('&', query), ct);
    }

    public Task<ApiResponse<DatacenterOverviewDto>> GetDatacenterOverviewAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<DatacenterOverviewDto>($"/datacenters/{E(datacenterId)}/overview", ct);

    public Task<ApiResponse<IReadOnlyList<GuestIpsDto>>> GetGuestIpsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestIpsDto>>($"/datacenters/{E(datacenterId)}/guest-ips", ct);

    public Task<ApiResponse<IReadOnlyList<GuestVnetsDto>>> GetGuestVnetsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestVnetsDto>>($"/datacenters/{E(datacenterId)}/guest-vnets", ct);

    public Task<ApiResponse<IReadOnlyList<GuestAgentGapDto>>> GetGuestAgentGapsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestAgentGapDto>>($"/datacenters/{E(datacenterId)}/guest-agents", ct);

    public Task<ApiResponse<GuestAgentTriageDto>> GetGuestAgentTriageAsync(string datacenterId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<GuestAgentTriageDto>($"/datacenters/{E(datacenterId)}/guest-agents/triage{(refresh ? "?refresh=true" : "")}", ct);

    // --- VM / CT ---

    public Task<ApiResponse<GuestDetailDto>> GetGuestAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestDetailDto>(Guest(datacenterId, vmId), ct);

    public Task<ApiResponse<IReadOnlyList<GuestIpAddress>>> GetGuestAddressesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestIpAddress>>($"{Guest(datacenterId, vmId)}/addresses", ct);

    public Task<ApiResponse<IReadOnlyList<GuestFileSystemDto>>> GetGuestFileSystemsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestFileSystemDto>>($"{Guest(datacenterId, vmId)}/filesystems", ct);

    public Task<ApiResponse<IReadOnlyList<RrdPoint>>> GetGuestRrdAsync(string datacenterId, int vmId, string timeframe, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<RrdPoint>>($"{Guest(datacenterId, vmId)}/rrd?timeframe={E(timeframe)}", ct);

    public Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/power", new PowerRequest { Action = action }, ct);

    public Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? shutdown, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/power",
            new PowerRequest { Action = action, TimeoutSeconds = shutdown?.TimeoutSeconds, ForceStop = shutdown?.ForceStop ?? false }, ct);

    public Task<ApiResponse<OperationResult>> PowerAsync(string datacenterId, int vmId, PowerAction action, ShutdownOptions? shutdown, string? retryOf,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/power",
            new PowerRequest { Action = action, TimeoutSeconds = shutdown?.TimeoutSeconds, ForceStop = shutdown?.ForceStop ?? false, RetryOf = retryOf }, ct);

    public Task<ApiResponse<BulkPowerResult>> BulkPowerAsync(BulkPowerRequest request, CancellationToken ct = default) =>
        PostAsync<BulkPowerResult>("/guests/bulk-power", request, ct);

    public Task<ApiResponse<JobDto>> BulkPowerJobAsync(BulkPowerRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-power-job", request, ct);

    public Task<ApiResponse<JobDto>> BulkHaJobAsync(BulkHaRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-ha-job", request, ct);

    public Task<ApiResponse<JobDto>> BulkSnapshotJobAsync(BulkSnapshotRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-snapshot-job", request, ct);

    public Task<ApiResponse<BulkSnapshotLastPlanDto>> GetSnapshotLastPlanAsync(BulkSnapshotLastRequest request, CancellationToken ct = default) =>
        PostAsync<BulkSnapshotLastPlanDto>("/guests/bulk-snapshot-last-plan", request, ct);

    public Task<ApiResponse<JobDto>> BulkSnapshotLastJobAsync(BulkSnapshotLastRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>(request.Action switch
        {
            SnapshotLastAction.Rollback => "/guests/bulk-snapshot-rollback-job",
            SnapshotLastAction.RollbackDelete => "/guests/bulk-snapshot-rollback-delete-job",
            _ => "/guests/bulk-snapshot-delete-job"
        }, request, ct);

    public Task<ApiResponse<JobDto>> BulkMigrateAsync(BulkMigrateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-migrate", request, ct);

    public Task<ApiResponse<BulkMigrationPlanDto>> GetBulkMigrationPlanAsync(BulkMigrationPlanRequest request, CancellationToken ct = default) =>
        PostAsync<BulkMigrationPlanDto>("/guests/bulk-migration-plan", request, ct);

    public Task<ApiResponse<BulkPowerResult>> BulkBackupAsync(BulkBackupRequest request, CancellationToken ct = default) =>
        PostAsync<BulkPowerResult>("/guests/bulk-backup", request, ct);

    public Task<ApiResponse<BulkPowerResult>> BulkHaAsync(BulkHaRequest request, CancellationToken ct = default) =>
        PostAsync<BulkPowerResult>("/guests/bulk-ha", request, ct);

    public Task<ApiResponse<OperationResult>> UpdateConfigAsync(string datacenterId, int vmId, GuestConfigUpdateRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/config"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        SendApiAsync<ConsoleTicketDto>(() => http.PostAsync(Url($"{Guest(datacenterId, vmId)}/console"), null, ct), ct);

    public Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, CancellationToken ct = default) =>
        OpenConsoleAsync(datacenterId, vmId, mode, null, ct);

    public Task<ApiResponse<ConsoleTicketDto>> OpenConsoleAsync(string datacenterId, int vmId, ConsoleMode mode, long? aiConversation, CancellationToken ct = default) =>
        SendApiAsync<ConsoleTicketDto>(() => http.PostAsync(Url($"{Guest(datacenterId, vmId)}/console?mode={mode}{(aiConversation is { } id ? $"&aiConversation={id}" : "")}"), null, ct), ct);

    public Task<ApiResponse<OperationResult>> SetOnbootAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/onboot"), new OnbootRequest { Enabled = enabled },
            _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> ConvertToTemplateAsync(string datacenterId, int vmId, string confirmName, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/template", new TemplateConvertRequest { ConfirmName = confirmName }, ct);

    public Task<ApiResponse<GuestNicLinkDto>> GetNicLinkAsync(string datacenterId, int vmId, string key, CancellationToken ct = default) =>
        GetAsync<GuestNicLinkDto>($"{Guest(datacenterId, vmId)}/nics/{Uri.EscapeDataString(key)}/link", ct);

    public Task<ApiResponse<OperationResult>> SetNicLinkAsync(string datacenterId, int vmId, string key, bool connected, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/nics/{Uri.EscapeDataString(key)}/link"),
            new GuestNicLinkRequest { Connected = connected }, _PostOptions, ct), ct);

    public Task<ApiResponse<RamReductionDto>> GetRamReductionAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<RamReductionDto>($"/guests/ram-reduction?datacenterId={Uri.EscapeDataString(datacenterId)}&node={Uri.EscapeDataString(node)}", ct);

    public Task<ApiResponse<BulkPowerResult>> BulkReduceMemoryAsync(BulkMemoryRequest request, CancellationToken ct = default) =>
        PostAsync<BulkPowerResult>("/guests/bulk-ram-reduction", request, ct);

    public Task<ApiResponse<NodeIoLoadDto>> GetNodeIoLoadAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<NodeIoLoadDto>($"/guests/io-load?datacenterId={Uri.EscapeDataString(datacenterId)}&node={Uri.EscapeDataString(node)}", ct);

    public Task<ApiResponse<GuestIoLimitsDto>> GetIoLimitsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestIoLimitsDto>($"{Guest(datacenterId, vmId)}/io-limits", ct);

    public Task<ApiResponse<OperationResult>> SetIoLimitsAsync(string datacenterId, int vmId, GuestIoLimitsRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/io-limits"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> SetProtectionAsync(string datacenterId, int vmId, bool enabled, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/protection"), new GuestProtectionRequest { Protected = enabled },
            _PostOptions, ct), ct);

    public Task<ApiResponse<JobDto>> BulkProtectionJobAsync(BulkProtectionRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-protection-job", request, ct);

    public Task<ApiResponse<JobDto>> BulkAgentJobAsync(BulkAgentRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/bulk-agent-job", request, ct);

    public Task<ApiResponse<IReadOnlyList<GuestTarget>>> GetProtectedGuestsAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<GuestTarget>>("/guests/protected", new BulkProtectionRequest { Targets = targets }, ct);

    public Task<ApiResponse<IReadOnlyList<SnapshotDto>>> GetSnapshotsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SnapshotDto>>($"{Guest(datacenterId, vmId)}/snapshots", ct);

    public Task<ApiResponse<OperationResult>> CreateSnapshotAsync(string datacenterId, int vmId, SnapshotCreateRequest request,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/snapshots", request, ct);

    public Task<ApiResponse<OperationResult>> RollbackSnapshotAsync(string datacenterId, int vmId, string snapshot, SnapshotRollbackRequest request,
        CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/snapshots/{E(snapshot)}/rollback", request, ct);

    public Task<ApiResponse<OperationResult>> DeleteSnapshotAsync(string datacenterId, int vmId, string snapshot, string confirmName, DateTimeOffset? created,
        CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Guest(datacenterId, vmId)}/snapshots/{E(snapshot)}?confirmName={E(confirmName)}"
            + (created is { } at ? $"&created={E(at.ToString("O", CultureInfo.InvariantCulture))}" : "")), ct), ct);

    public Task<ApiResponse<GuestBackupsDto>> GetBackupsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestBackupsDto>($"{Guest(datacenterId, vmId)}/backups", ct);

    public Task<ApiResponse<OperationResult>> BackupAsync(string datacenterId, int vmId, BackupRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/backups", request, ct);

    public Task<ApiResponse<OperationResult>> RestoreBackupAsync(string datacenterId, int vmId, RestoreRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/backups/restore", request, ct);

    public Task<ApiResponse<MigrationPlanDto>> GetMigrationPlanAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<MigrationPlanDto>($"{Guest(datacenterId, vmId)}/migration-plan", ct);

    public Task<ApiResponse<IReadOnlyList<MigrationTargetNodeDto>>> GetBulkMigrationTargetsAsync(string datacenterId, IReadOnlyList<int> vmIds,
        CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<MigrationTargetNodeDto>>(
            $"/guests/migration-targets?datacenterId={E(datacenterId)}{string.Concat(vmIds.Select(id => $"&vmIds={id.ToString(CultureInfo.InvariantCulture)}"))}",
            ct);

    public Task<ApiResponse<OperationResult>> MigrateAsync(string datacenterId, int vmId, MigrateRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/migrate", request, ct);

    public Task<ApiResponse<IReadOnlyList<StorageSummary>>> GetDiskTargetStoragesAsync(string datacenterId, int vmId, string? use = null,
        CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<StorageSummary>>($"{Guest(datacenterId, vmId)}/disk-storages{(use is null ? "" : $"?use={E(use)}")}", ct);

    public Task<ApiResponse<OperationResult>> MoveDiskAsync(string datacenterId, int vmId, MoveDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks/move", request, ct);

    public Task<ApiResponse<CloneOptionsDto>> GetCloneOptionsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<CloneOptionsDto>($"{Guest(datacenterId, vmId)}/clone-options", ct);

    public Task<ApiResponse<OperationResult>> CloneAsync(string datacenterId, int vmId, CloneRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/clone", request, ct);

    public Task<ApiResponse<OperationResult>> AddNetworkAsync(string datacenterId, int vmId, AddNetworkRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/network", request, ct);

    public Task<ApiResponse<BackupJobsDto>> RunBackupJobAsync(string datacenterId, string id, CancellationToken ct = default) =>
        PostAsync<BackupJobsDto>($"/datacenters/{E(datacenterId)}/cluster-config/backup-jobs/{E(id)}/run", new { }, ct);

    public Task<ApiResponse<OperationResult>> UpdateNetworkAsync(string datacenterId, int vmId, string key, UpdateNetworkRequest request, CancellationToken ct = default) =>
        PutAsync<OperationResult>($"{Guest(datacenterId, vmId)}/network/{E(key)}", request, ct);

    public Task<ApiResponse<OperationResult>> RemoveNetworkAsync(string datacenterId, int vmId, string key, string? mac, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Guest(datacenterId, vmId)}/network/{E(key)}{(mac is null ? "" : $"?mac={E(mac)}")}"), ct), ct);

    public Task<ApiResponse<OperationResult>> UpdateContainerOptionsAsync(string datacenterId, int vmId, UpdateContainerOptionsRequest request, CancellationToken ct = default) =>
        PutAsync<OperationResult>($"{Guest(datacenterId, vmId)}/container/options", request, ct);

    public Task<ApiResponse<OperationResult>> AddMountPointAsync(string datacenterId, int vmId, AddMountPointRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/container/mounts", request, ct);

    public Task<ApiResponse<OperationResult>> ConvertContainerAsync(string datacenterId, int vmId, ConvertContainerRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/container/convert", request, ct);

    public Task<ApiResponse<OperationResult>> SetGuestUserPasswordAsync(string datacenterId, int vmId, GuestPasswordRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/agent/password", request, ct);

    public Task<ApiResponse<OperationResult>> AddDiskAsync(string datacenterId, int vmId, AddDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks", request, ct);

    public Task<ApiResponse<OperationResult>> UpdateDiskAsync(string datacenterId, int vmId, UpdateDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks/edit", request, ct);

    public Task<ApiResponse<OperationResult>> DetachDiskAsync(string datacenterId, int vmId, DetachDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks/detach", request, ct);

    public Task<ApiResponse<OperationResult>> AttachDiskAsync(string datacenterId, int vmId, AttachDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks/attach", request, ct);

    public Task<ApiResponse<OperationResult>> SetBootOrderAsync(string datacenterId, int vmId, BootOrderRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/boot-order", request, ct);

    public Task<ApiResponse<OperationResult>> AddCloudInitDriveAsync(string datacenterId, int vmId, AddCloudInitDriveRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/cloudinit-drive", request, ct);

    public Task<ApiResponse<OperationResult>> RemoveDiskAsync(string datacenterId, int vmId, RemoveDiskRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/disks/remove", request, ct);

    public Task<ApiResponse<JobDto>> MoveDisksAsync(string datacenterId, int vmId, MoveDisksRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Guest(datacenterId, vmId)}/disks/move-many", request, ct);

    public Task<ApiResponse<JobDto>> MigrateAndMoveDisksAsync(string datacenterId, int vmId, MigrateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Guest(datacenterId, vmId)}/migrate-and-move-disks", request, ct);

    public Task<ApiResponse<OperationResult>> SetHaAsync(string datacenterId, int vmId, HaRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/ha"), request, _PostOptions, ct), ct);

    /// <summary>Repairs an HA service in error: resource removed then put back with the same options, the VM is not stopped.</summary>
    public Task<ApiResponse<OperationResult>> RepairHaAsync(string datacenterId, int vmId, string? job = null, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PostAsync(Url($"{Guest(datacenterId, vmId)}/ha/repair" + (job is null ? "" : $"?job={E(job)}")), null, ct), ct);

    public Task<ApiResponse<OperationResult>> RemoveHaAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Guest(datacenterId, vmId)}/ha"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<TaskDto>>> GetGuestTasksAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TaskDto>>($"{Guest(datacenterId, vmId)}/tasks", ct);

    public Task<ApiResponse<IReadOnlyList<AuditEntryDto>>> GetGuestOperationsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AuditEntryDto>>($"/audit/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}", ct);

    public Task<ApiResponse<GuestDeletionDto?>> GetGuestDeletionAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestDeletionDto?>($"/audit/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}/deletion", ct);

    public Task<ApiResponse<GuestNetworkChoicesDto>> GetGuestNetworkChoicesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestNetworkChoicesDto>($"{Guest(datacenterId, vmId)}/network-choices", ct);

    public Task<ApiResponse<IReadOnlyList<HaGroupDto>>> GetHaGroupsAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<HaGroupDto>>($"{Guest(datacenterId, vmId)}/ha-groups", ct);

    // --- Taches ---

    public Task<ApiResponse<int>> GetTaskFailuresAsync(int hours, CancellationToken ct = default) =>
        GetAsync<int>(string.Create(CultureInfo.InvariantCulture, $"/tasks/failures?hours={hours}"), ct);

    public Task<ApiResponse<IReadOnlyList<TaskDto>>> GetTasksAsync(string? datacenterId = null, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TaskDto>>(string.IsNullOrEmpty(datacenterId) ? "/tasks" : $"/tasks?datacenterId={E(datacenterId)}", ct);

    public Task<ApiResponse<IReadOnlyList<TaskDto>>> GetTrackedTasksAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TaskDto>>("/tasks/tracked", ct);

    public Task<ApiResponse<TaskLogDto>> GetTaskLogAsync(string datacenterId, string upid, CancellationToken ct = default) =>
        GetAsync<TaskLogDto>($"/tasks/log?datacenterId={E(datacenterId)}&upid={E(upid)}", ct);

    public Task<ApiResponse<OperationResult>> StopTaskAsync(string datacenterId, string upid, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"/tasks?datacenterId={E(datacenterId)}&upid={E(upid)}"), ct), ct);

    public Task<ApiResponse<TaskDto>> FollowTaskAsync(string datacenterId, string upid, CancellationToken ct = default) =>
        SendApiAsync<TaskDto>(() => http.PostAsync(Url($"/tasks/follow?datacenterId={E(datacenterId)}&upid={E(upid)}"), null, ct), ct);

    // --- Serveurs PBS ---

    public async Task<ApiResponse<IReadOnlyList<DatacenterDto>>> GetPbsServersAsync(CancellationToken ct = default)
    {
        var response = await GetAsync<IReadOnlyList<DatacenterDto>>("/pbs", ct);
        if (response.Data is { } list)
            RouteNames.Remember(EndpointKind.Pbs, list.Select(d => (d.Id, d.Name)), complete: false);
        return response;
    }

    public Task<ApiResponse<DatacenterDto>> GetPbsServerAsync(string id, CancellationToken ct = default) => GetAsync<DatacenterDto>($"/pbs/{E(id)}", ct);

    public Task<ApiResponse<DatacenterDto>> CreatePbsServerAsync(DatacenterUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<DatacenterDto>("/pbs", request, ct);

    public Task<ApiResponse<DatacenterDto>> UpdatePbsServerAsync(string id, DatacenterUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<DatacenterDto>(() => http.PutAsJsonAsync(Url($"/pbs/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeletePbsServerAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/pbs/{E(id)}"), ct), ct);

    public Task<ApiResponse<ConnectionTestResult>> TestPbsConnectionAsync(ConnectionTestRequest request, CancellationToken ct = default) =>
        PostAsync<ConnectionTestResult>("/pbs/test", request, ct);

    public Task<ApiResponse<ArmingStatusDto>> DisarmPbsAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<ArmingStatusDto>(() => http.DeleteAsync(Url($"/pbs/{E(id)}/arming"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<PbsOverviewDto>>> GetPbsOverviewsAsync(bool refresh = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PbsOverviewDto>>(refresh ? "/pbs/overview?refresh=true" : "/pbs/overview", ct);

    public Task<ApiResponse<PbsOverviewDto>> GetPbsOverviewAsync(string id, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<PbsOverviewDto>($"/pbs/{E(id)}/overview{(refresh ? "?refresh=true" : "")}", ct);

    public Task<ApiResponse<IReadOnlyList<TaskDto>>> GetPbsTasksAsync(string id, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<TaskDto>>($"/pbs/{E(id)}/tasks", ct);

    public Task<ApiResponse<OperationResult>> PbsGarbageCollectAsync(string id, string store, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PostAsync(Url($"/pbs/{E(id)}/datastores/{E(store)}/gc"), null, ct), ct);

    public Task<ApiResponse<GuestDeletePlanDto>> GetGuestDeletePlanAsync(IReadOnlyList<GuestTarget> targets, CancellationToken ct = default) =>
        PostAsync<GuestDeletePlanDto>("/guests/delete-plan", new GuestDeleteRequest { Targets = targets }, ct);

    public Task<ApiResponse<JobDto>> DeleteGuestsAsync(GuestDeleteRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guests/delete", request, ct);

    public Task<ApiResponse<JobDto>> RunPbsGroupsAsync(string id, string store, PbsGroupsRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/pbs/{E(id)}/datastores/{E(store)}/groups/run", request, ct);

    public Task<ApiResponse<OperationResult>> RunPbsSnapshotAsync(string id, string store, PbsSnapshotRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/datastores/{E(store)}/snapshots/run", request, ct);

    public Task<ApiResponse<OperationResult>> PrunePbsAsync(string id, string store, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/datastores/{E(store)}/prune", new { }, ct);

    public Task<ApiResponse<PbsPruneSimulationDto>> SimulatePrunePbsAsync(string id, string store, CancellationToken ct = default) =>
        GetAsync<PbsPruneSimulationDto>($"/pbs/{E(id)}/datastores/{E(store)}/prune/simulation", ct);

    public Task<ApiResponse<IReadOnlyList<PbsSearchItemDto>>> SearchPbsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<PbsSearchItemDto>>("/pbs/search", ct);

    public Task<ApiResponse<OperationResult>> PbsVerifyAsync(string id, string store, PbsDatastoreActionRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/pbs/{E(id)}/datastores/{E(store)}/verify", request, ct);

    // --- Tools (scripts) and jobs ---

    public Task<ApiResponse<ToolPreviewDto>> PreviewToolAsync(string datacenterId, string tool, string? choice, bool option, bool haMaintenance = false,
        CancellationToken ct = default) =>
        GetAsync<ToolPreviewDto>($"/datacenters/{E(datacenterId)}/tools/{E(tool)}/preview?option={Bool(option)}"
            + (haMaintenance ? "&haMaintenance=true" : "") + (string.IsNullOrEmpty(choice) ? "" : $"&choice={E(choice)}"), ct);

    /// <summary>VMs that left their node because of a maintenance and have not been brought back yet (page badge, "Evacuated" tile).</summary>
    public Task<ApiResponse<IReadOnlyList<EvacuatedGuestDto>>> GetEvacuatedGuestsAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<EvacuatedGuestDto>>($"/datacenters/{E(datacenterId)}/evacuated", ct);

    public Task<ApiResponse<JobDto>> ApplyToolAsync(string datacenterId, string tool, ToolApplyRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/tools/{E(tool)}/apply", request, ct);

    public Task<ApiResponse<IReadOnlyList<JobDto>>> GetJobsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<JobDto>>("/jobs", ct);

    public Task<ApiResponse<OperationDto>> GetOperationAsync(string number, CancellationToken ct = default) => GetAsync<OperationDto>($"/operations/{E(number)}", ct);

    public Task<ApiResponse<JobDto>> GetJobAsync(string id, CancellationToken ct = default) => GetAsync<JobDto>($"/jobs/{E(id)}", ct);

    public Task<ApiResponse<bool>> CancelJobAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.PostAsync(Url($"/jobs/{E(id)}/cancel"), null, ct), ct);

    // --- Rapports ---

    // Last result, without running the checks again; refresh: manual rerun (POST, see ProxmoxApiClient.Sante.cs).
    public Task<ApiResponse<HealthReportDto>> GetHealthAsync(bool refresh = false, CancellationToken ct = default) =>
        refresh ? RefreshHealthAsync(null, ct) : GetAsync<HealthReportDto>("/health", ct);

    // Capacity, updates, Ceph: last background reading (ReportsScheduler); refresh: read again right away ("Refresh").
    public Task<ApiResponse<CapacityReportDto>> GetCapacityAsync(string datacenterId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<CapacityReportDto>($"/datacenters/{E(datacenterId)}/capacity{(refresh ? "?refresh=true" : "")}", ct);

    public Task<ApiResponse<IReadOnlyList<NodeUpdatesDto>>> GetUpdatesAsync(string datacenterId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<NodeUpdatesDto>>($"/datacenters/{E(datacenterId)}/updates{(refresh ? "?refresh=true" : "")}", ct);

    public Task<ApiResponse<ReportsSummaryDto>> GetReportsSummaryAsync(CancellationToken ct = default) => GetAsync<ReportsSummaryDto>("/reports/summary", ct);

    public Task<ApiResponse<JobDto>> RefreshReportAsync(string report, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/reports/{E(report)}/refresh", new { }, ct);

    public Task<ApiResponse<OperationResult>> RefreshUpdatesAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/updates/{E(node)}/refresh"), null, ct), ct);

    public Task<ApiResponse<OperationResult>> ApplyCephPgAsync(string datacenterId, string pool, int pgNum, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/pools/{E(pool)}/pg", new CephPgRequest { PgNum = pgNum }, ct);

    public Task<ApiResponse<CephPauseDto>> GetCephPauseAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CephPauseDto>($"/datacenters/{E(datacenterId)}/ceph/pause", ct);

    public Task<ApiResponse<OperationResult>> SetCephPauseAsync(string datacenterId, CephPauseRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/ceph/pause", request, ct);

    public Task<ApiResponse<HealthDecisionDto>> IgnorePraRiskAsync(PraIgnoreRequest request, CancellationToken ct = default) =>
        PostAsync<HealthDecisionDto>("/reports/pra/decisions", request, ct);

    // --- Audit ---

    public Task<ApiResponse<AuditPage>> GetAuditAsync(AuditQuery query, CancellationToken ct = default) =>
        GetAsync<AuditPage>("/audit" + AuditQueryString(query), ct);

    public Task<ApiResponse<IReadOnlyList<AuditDatacenterDto>>> GetAuditDatacentersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AuditDatacenterDto>>("/audit/datacenters", ct);

    public Task<ApiResponse<AuditSummaryDto>> GetAuditSummaryAsync(CancellationToken ct = default) => GetAsync<AuditSummaryDto>("/audit/summary", ct);

    public Task<ApiResponse<ConfigurationSummaryDto>> GetConfigurationSummaryAsync(CancellationToken ct = default) =>
        GetAsync<ConfigurationSummaryDto>("/configuration", ct);

    public Task<ApiResponse<ConfigurationExportDto>> ExportConfigurationAsync(ConfigurationExportRequest request, CancellationToken ct = default) =>
        PostAsync<ConfigurationExportDto>("/configuration/export", request, ct);

    public Task<ApiResponse<ConfigurationImportReportDto>> VerifyConfigurationAsync(ConfigurationImportRequest request, CancellationToken ct = default) =>
        PostAsync<ConfigurationImportReportDto>("/configuration/verifier", request, ct);

    public Task<ApiResponse<ConfigurationImportReportDto>> ImportConfigurationAsync(ConfigurationImportRequest request, CancellationToken ct = default) =>
        PostAsync<ConfigurationImportReportDto>("/configuration/importer", request, ct);

    public Task<ApiResponse<ConfigurationDemoDto>> GetConfigurationDemoAsync(CancellationToken ct = default) =>
        GetAsync<ConfigurationDemoDto>("/configuration/demo", ct);

    public Task<ApiResponse<ConfigurationImportReportDto>> LoadConfigurationDemoAsync(CancellationToken ct = default) =>
        PostAsync<ConfigurationImportReportDto>("/configuration/demo", new { }, ct);

    public async Task<ApiResponse<AuditExportDto>> ExportAuditCsvAsync(AuditQuery query, CancellationToken ct = default)
    {
        FlowViewAs();
        try
        {
            using var response = await http.GetAsync(Url("/audit/export" + AuditQueryString(query with { Before = null })), ct);
            if (response.IsSuccessStatusCode)
            {
                // Cap reached (X-Audit-Export-Limit header): the page says so, the file too.
                int? limit = response.Headers.TryGetValues("X-Audit-Export-Limit", out var values)
                             && int.TryParse(values.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;
                return ApiResponse<AuditExportDto>.Ok(new AuditExportDto { Content = await response.Content.ReadAsByteArrayAsync(ct), TruncatedAt = limit });
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return TransportError<AuditExportDto>(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Network_HttpStatus, (int)response.StatusCode, response.StatusCode), Truncate(body));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return TransportError<AuditExportDto>(Messages.Error_Network_Connection, ex.ToString());
        }
    }

    // ------------------------------------------------------------------------------------------------

    private string Url(string path) => _BaseUrl + path;

    private static string E(string value) => Uri.EscapeDataString(value);

    /// <summary>Boolean of a query string, as the API reads it: "true" or "false".</summary>
    private static string Bool(bool value) => value ? "true" : "false";

    private static string Guest(string datacenterId, int vmId) =>
        $"/datacenters/{E(datacenterId)}/guests/{vmId.ToString(CultureInfo.InvariantCulture)}";

    private static string AuditQueryString(AuditQuery query)
    {
        var parts = new List<string>();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add($"{key}={E(value)}");
        }

        Add("search", query.Search);
        Add("from", query.From?.ToString("O", CultureInfo.InvariantCulture));
        Add("to", query.To?.ToString("O", CultureInfo.InvariantCulture));
        Add("module", query.Module);
        Add("action", query.Action);
        Add("entityType", query.EntityType);
        // Multiple-choice filters: one repeated parameter per checked value.
        foreach (var module in query.Modules ?? [])
            Add("modules", module);
        foreach (var action in query.Actions ?? [])
            Add("actions", action);
        foreach (var entityType in query.EntityTypes ?? [])
            Add("entityTypes", entityType);
        Add("datacenterId", query.DatacenterId);
        foreach (var datacenter in query.DatacenterIds ?? [])
            Add("datacenterIds", datacenter);
        foreach (var role in query.Roles ?? [])
            Add("roles", role);
        Add("correlationId", query.CorrelationId);
        Add("user", query.User);
        if (query.FailuresOnly)
            Add("failuresOnly", Bool(true));
        foreach (var origin in query.Origins ?? [])
            Add("origins", origin);
        if (query.HideLogins)
            Add("hideLogins", Bool(true));
        Add("entityId", query.EntityId);
        Add("before", query.Before?.ToString(CultureInfo.InvariantCulture));
        Add("pageSize", query.PageSize.ToString(CultureInfo.InvariantCulture));
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }

    // --- Droits ---

    public Task<ApiResponse<EffectiveAccessDto>> GetMyAccessAsync(CancellationToken ct = default) => GetAsync<EffectiveAccessDto>("/me/access", ct);

    public Task<ApiResponse<EffectiveAccessDto>> GetAccessAsync(string principal, CancellationToken ct = default) =>
        GetAsync<EffectiveAccessDto>($"/rights/access/{E(principal)}", ct);

    public Task<ApiResponse<IReadOnlyList<UserDto>>> GetUsersAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<UserDto>>("/rights/users", ct);

    public Task<ApiResponse<UserDto>> UpdateUserAsync(string id, UserUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<UserDto>(() => http.PutAsJsonAsync(Url($"/rights/users/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteUserAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/rights/users/{E(id)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<GroupDto>>> GetGroupsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<GroupDto>>("/rights/groups", ct);

    public Task<ApiResponse<GroupDto>> CreateGroupAsync(GroupUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<GroupDto>("/rights/groups", request, ct);

    public Task<ApiResponse<GroupDto>> UpdateGroupAsync(string id, GroupUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<GroupDto>(() => http.PutAsJsonAsync(Url($"/rights/groups/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<GroupDto>> SetGroupMembersAsync(string id, GroupMembersRequest request, CancellationToken ct = default) =>
        SendApiAsync<GroupDto>(() => http.PutAsJsonAsync(Url($"/rights/groups/{E(id)}/members"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteGroupAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/rights/groups/{E(id)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<AssignmentDto>>> GetAssignmentsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AssignmentDto>>("/rights/assignments", ct);

    public Task<ApiResponse<AssignmentDto>> GrantAsync(AssignmentRequest request, CancellationToken ct = default) =>
        PostAsync<AssignmentDto>("/rights/assignments", request, ct);

    public Task<ApiResponse<RevokeResultDto>> RevokeAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<RevokeResultDto>(() => http.DeleteAsync(Url($"/rights/assignments/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<AdminRevocationDto>>> GetAdminRevocationsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AdminRevocationDto>>("/rights/admin-revocations", ct);

    public Task<ApiResponse<AdminRevocationDto>> DecideAdminRevocationAsync(string id, bool confirm, ArmRequest? code = null, CancellationToken ct = default) =>
        PostAsync<AdminRevocationDto>($"/rights/admin-revocations/{E(id)}/{(confirm ? "confirm" : "refuse")}", code ?? new ArmRequest(), ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetAdminRevocationCodeAsync(string id, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/rights/admin-revocations/{E(id)}/code", new { }, ct);

    public Task<ApiResponse<AdminRevocationDto>> CancelAdminRevocationAsync(string id, CancellationToken ct = default) =>
        PostAsync<AdminRevocationDto>($"/rights/admin-revocations/{E(id)}/cancel", new { }, ct);

    public Task<ApiResponse<AdminRevocationDto>> GetAdminRevocationLinkAsync(string token, CancellationToken ct = default) =>
        PostAsync<AdminRevocationDto>("/rights/admin-revocations/link", new AdminRevocationLinkRequest { Token = token }, ct);

    public Task<ApiResponse<AdminRevocationDto>> DecideAdminRevocationLinkAsync(string token, bool confirm, ArmRequest? code = null, CancellationToken ct = default) =>
        PostAsync<AdminRevocationDto>($"/rights/admin-revocations/link/{(confirm ? "confirm" : "refuse")}",
            new AdminRevocationLinkRequest { Token = token, ChallengeId = code?.ChallengeId, Code = code?.Code }, ct);

    // --- Labo ---

    public Task<ApiResponse<AccueilLaboDto>> GetAccueilLaboAsync(CancellationToken ct = default) => GetAsync<AccueilLaboDto>("/labo/accueil", ct);

    public Task<ApiResponse<IReadOnlyList<string>>> GetLaboVmNamesAsync(string name, int count, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<string>>($"/labo/vm-names?name={E(name)}&count={count}", ct);

    public Task<ApiResponse<LaboEnvironmentDto>> GetLaboEnvironmentAsync(string id, CancellationToken ct = default) =>
        GetAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}", ct);

    public Task<ApiResponse<LaboEnvironmentDto>> CreateLaboEnvironmentAsync(LaboCreateRequest request, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>("/labo/environments", request, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboPowerAsync(string id, LaboPowerAction action, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/power", new LaboPowerRequest { Action = action }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboResetAsync(string id, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/reset", new { }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboPromoteAsync(string id, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/promote", new { }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboCreateSnapshotAsync(string id, string name, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/snapshots", new LaboSnapshotRequest { Name = name }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboRestoreSnapshotAsync(string id, string name, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/snapshots/{E(name)}/restore", new { }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboDeleteSnapshotAsync(string id, string name, CancellationToken ct = default) =>
        SendApiAsync<LaboEnvironmentDto>(() => http.DeleteAsync(Url($"/labo/environments/{E(id)}/snapshots/{E(name)}"), ct), ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboExtendAsync(string id, int? days = null, CancellationToken ct = default) =>
        PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/extend", new LaboExtendRequest { Days = days }, ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboSkipShutdownAsync(string id, CancellationToken ct = default) => PostAsync<LaboEnvironmentDto>($"/labo/environments/{E(id)}/skip-shutdown", new { }, ct);

    public Task<ApiResponse<NotificationSilenceDto>> GetNotificationSilenceAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<NotificationSilenceDto>($"/datacenters/{E(datacenterId)}/notifications-silence", ct);

    public Task<ApiResponse<NotificationSilenceDto>> SetNotificationSilenceAsync(string datacenterId, NotificationSilenceRequest request, CancellationToken ct = default) =>
        SendApiAsync<NotificationSilenceDto>(() => http.PutAsJsonAsync(Url($"/datacenters/{E(datacenterId)}/notifications-silence"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<NotificationSilenceDto>> ClearNotificationSilenceAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<NotificationSilenceDto>(() => http.DeleteAsync(Url($"/datacenters/{E(datacenterId)}/notifications-silence"), ct), ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboSetNoteAsync(string id, LaboNoteRequest request, CancellationToken ct = default) =>
        SendApiAsync<LaboEnvironmentDto>(() => http.PutAsJsonAsync(Url($"/labo/environments/{E(id)}/note"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<LaboEnvironmentDto>> LaboSetOptionsAsync(string id, LaboOptionsRequest request, CancellationToken ct = default) =>
        SendApiAsync<LaboEnvironmentDto>(() => http.PutAsJsonAsync(Url($"/labo/environments/{E(id)}/options"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<LaboEnvironmentDto>> DeleteLaboEnvironmentAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<LaboEnvironmentDto>(() => http.DeleteAsync(Url($"/labo/environments/{E(id)}"), ct), ct);

    public Task<ApiResponse<LaboCredentialsDto>> GetLaboCredentialsAsync(string id, int vmId, CancellationToken ct = default) =>
        GetAsync<LaboCredentialsDto>($"/labo/environments/{E(id)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}/credentials", ct);

    public Task<ApiResponse<string>> GetLaboRdpAsync(string id, int vmId, CancellationToken ct = default) =>
        GetAsync<string>($"/labo/environments/{E(id)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}/rdp", ct);

    public Task<ApiResponse<ArmingStatusDto>> GetLaboArmingAsync(CancellationToken ct = default) => GetAsync<ArmingStatusDto>("/labo/arming", ct);

    public Task<ApiResponse<JobDto?>> GetLaboJobAsync(string id, CancellationToken ct = default) => GetAsync<JobDto?>($"/labo/environments/{E(id)}/job", ct);

    public Task<ApiResponse<LaboSettingsDto>> GetLaboSettingsAsync(CancellationToken ct = default) => GetAsync<LaboSettingsDto>("/labo/admin/settings", ct);

    public Task<ApiResponse<LaboSettingsDto>> SaveLaboSettingsAsync(LaboSettingsDto settings, CancellationToken ct = default) =>
        SendApiAsync<LaboSettingsDto>(() => http.PutAsJsonAsync(Url("/labo/admin/settings"), settings, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> RemoveLaboTemplateAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/labo/admin/templates/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);

    public Task<ApiResponse<LaboModelDto>> SaveLaboModelAsync(long? id, LaboModelRequest request, CancellationToken ct = default) =>
        id is { } existing
            ? SendApiAsync<LaboModelDto>(() => http.PutAsJsonAsync(Url($"/labo/admin/models/{existing.ToString(CultureInfo.InvariantCulture)}"), request,
                _PostOptions, ct), ct)
            : PostAsync<LaboModelDto>("/labo/admin/models", request, ct);

    public Task<ApiResponse<bool>> DeleteLaboModelAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/labo/admin/models/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<LaboQuotaDto>>> GetLaboQuotasAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LaboQuotaDto>>("/labo/admin/quotas", ct);

    public Task<ApiResponse<IReadOnlyList<LaboQuotaDto>>> SaveLaboQuotasAsync(IReadOnlyList<LaboQuotaDto> quotas, CancellationToken ct = default) =>
        SendApiAsync<IReadOnlyList<LaboQuotaDto>>(() => http.PutAsJsonAsync(Url("/labo/admin/quotas"), quotas, _PostOptions, ct), ct);

    public Task<ApiResponse<IReadOnlyList<LaboEnvironmentDto>>> GetAllLaboEnvironmentsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<LaboEnvironmentDto>>("/labo/admin/environments", ct);

    private Task<ApiResponse<T>> GetAsync<T>(string path, CancellationToken ct) => SendApiAsync<T>(() => http.GetAsync(Url(path), ct), ct);

    private Task<ApiResponse<T>> PostAsync<T>(string path, object body, CancellationToken ct) =>
        SendApiAsync<T>(() => http.PostAsJsonAsync(Url(path), body, _PostOptions, ct), ct);

    /// <summary>
    ///     "View as": the circuit's target follows this call up to <see cref="ApiAuthorizationMessageHandler" />, which sets the header on
    ///     the request itself (never on the client's shared headers, which two simultaneous calls would modify).
    /// </summary>
    private void FlowViewAs() => ViewAsFlow.Target = viewAs.Target;

    /// <summary>An order to a module that has to be signed: the person signs, and the same request leaves again, once. Given up: its refusal.</summary>
    private async Task<ApiResponse<T>> SendApiAsync<T>(Func<Task<HttpResponseMessage>> send, CancellationToken ct)
    {
        var answer = await SendOnceAsync<T>(send, null, ct);
        return ModuleOrderSigner.ToSign(answer.Error) is { } order && services?.GetService(typeof(ModuleOrderSigner)) is ModuleOrderSigner signer
            && await signer.SignAsync(order) is { } proof
                ? await SendOnceAsync<T>(send, proof, ct)
                : answer;
    }

    private async Task<ApiResponse<T>> SendOnceAsync<T>(Func<Task<HttpResponseMessage>> send, ModuleProofDto? proof, CancellationToken ct)
    {
        FlowViewAs();
        ModuleProofFlow.Proof = proof;
        try
        {
            using var response = await send();
            // Too many requests: the warning is sent into the person's circuit (the HTTP handler lives in another scope); never
            // for a prefetch (performance), the page will read live.
            if (response.StatusCode == HttpStatusCode.TooManyRequests && response.RequestMessage?.RequestUri?.AbsolutePath.EndsWith("/prefetch", StringComparison.Ordinal) != true)
                (services?.GetService(typeof(IToastService)) as IToastService)?.ShowWarning(Messages.Ui_RateLimited);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    if (JsonSerializer.Deserialize<ApiResponse<T>>(body, _ReadOptions) is { } parsed && (parsed.Success || parsed.Error is not null))
                        return parsed;
                }
                catch (JsonException)
                {
                    // A failure carries "data: null": it cannot be read into a value T (bool, int). The envelope is read again without its data, to
                    // keep the real API message ("Confirmation invalide…", not "L'API a repondu 400").
                    if (FailureOf<T>(body) is { } failure)
                        return failure;
                    // Otherwise, body outside the contract (proxy error page, HTML redirect): treated as a transport failure.
                }
            }

            return response.StatusCode == HttpStatusCode.Unauthorized
                ? ApiResponse<T>.FailWithDetails(ApiErrorCodes.Unauthorized, Messages.Error_SessionExpired, Truncate(body))
                : TransportError<T>(response.StatusCode == HttpStatusCode.TooManyRequests
                    ? Messages.Ui_RateLimited
                    : string.Format(CultureInfo.CurrentCulture, Messages.Error_Network_HttpStatus, (int)response.StatusCode, response.StatusCode), Truncate(body));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return TransportError<T>(Messages.Error_Network_Connection, ex.ToString());
        }
    }

    /// <summary>The error of a failure envelope (<c>success: false</c> and <c>error</c>), read without the data; null if the body is not one.</summary>
    internal static ApiResponse<T>? FailureOf<T>(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<ApiResponse<object>>(body, _ReadOptions) is { Success: false, Error: { } error } ? ApiResponse<T>.Fail(error) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ApiResponse<T> TransportError<T>(string message, string? technicalDetails) =>
        ApiResponse<T>.FailWithDetails(ApiErrorCodes.TransportError, message, technicalDetails);

    private static string? Truncate(string? body)
    {
        const int maxLength = 4000;
        if (string.IsNullOrWhiteSpace(body))
            return null;
        return body.Length <= maxLength ? body : string.Concat(body.AsSpan(0, maxLength), "\n[…]");
    }
}
