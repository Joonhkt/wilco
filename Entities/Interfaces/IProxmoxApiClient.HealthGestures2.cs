using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    /// <summary>Health, "Replicate to another node": eligible VMs, targets and free space.</summary>
    Task<ApiResponse<ReplicationPlanDto>> GetReplicationPlanAsync(string datacenterId, IEnumerable<int> vmIds, CancellationToken ct = default);

    /// <summary>Creates the chosen ZFS replications (arming, audit).</summary>
    Task<ApiResponse<OperationResult>> CreateReplicationsAsync(string datacenterId, ReplicationRequest request, CancellationToken ct = default);

    /// <summary>Health, failed migrations of the datacenter that can be retried.</summary>
    Task<ApiResponse<IReadOnlyList<FailedMigrationDto>>> GetFailedMigrationsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Plan of a retry: log, target and mode taken from the log, checks.</summary>
    Task<ApiResponse<MigrationRerunPlanDto>> GetMigrationRerunPlanAsync(string datacenterId, string upid, string? target = null, CancellationToken ct = default);

    /// <summary>Retries the failed migration (arming, audit).</summary>
    Task<ApiResponse<OperationResult>> RerunMigrationAsync(string datacenterId, MigrationRerunRequest request, CancellationToken ct = default);

    /// <summary>Health, silent PBS: classified cause, management card, power.</summary>
    Task<ApiResponse<PbsMuteDto>> GetPbsMuteAsync(string id, CancellationToken ct = default);

    /// <summary>Powers on the PBS through its management card (arming, audit).</summary>
    Task<ApiResponse<PbsMuteDto>> PbsPowerOnAsync(string id, CancellationToken ct = default);

    /// <summary>Restarts the PBS service with the SSH key (arming, audit).</summary>
    Task<ApiResponse<OperationResult>> PbsRestartServiceAsync(string id, CancellationToken ct = default);

    /// <summary>Declares the PBS management card (password in the vault, never read back).</summary>
    Task<ApiResponse<PbsMuteDto>> SavePbsCardAsync(string id, ManagementCardRequest request, CancellationToken ct = default);
}
