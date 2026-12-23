using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Free host RAM" (Tools › VMs in bulk) ---
    /// <remarks><paramref name="fresh" />: the up-to-date analysis, after a stored analysis served with <c>Refreshing</c>.</remarks>
    Task<ApiResponse<RamReclaimAnalysisDto>> GetRamReclaimAnalysisAsync(string datacenterId, string? node = null, bool fresh = false, CancellationToken ct = default);
    Task<ApiResponse<RamReclaimNodeSummaryDto>> GetRamReclaimNodeSummaryAsync(string datacenterId, string node, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> ApplyRamReclaimAsync(string datacenterId, RamReclaimRequest request, CancellationToken ct = default);
    Task<ApiResponse<RamReclaimProgressDto>> GetRamReclaimProgressAsync(string datacenterId, string jobId, CancellationToken ct = default);
}
