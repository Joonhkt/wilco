using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Liens corosync ---

    /// <summary>Corosync links of the cluster and quorum read just now (nothing is modified).</summary>
    Task<ApiResponse<CorosyncLinksDto>> GetCorosyncLinksAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Edits a link 1 to 7 (one job: one node at a time, automatic rollback).</summary>
    Task<ApiResponse<JobDto>> EditCorosyncLinkAsync(string datacenterId, CorosyncLinkEditRequest request, CancellationToken ct = default);

    /// <summary>Removes a link 1 to 7 (one job, automatic rollback).</summary>
    Task<ApiResponse<JobDto>> RemoveCorosyncLinkAsync(string datacenterId, CorosyncLinkRemoveRequest request, CancellationToken ct = default);
}
