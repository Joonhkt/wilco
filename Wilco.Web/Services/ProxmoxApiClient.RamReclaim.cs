using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Free host RAM" (Tools › VMs in bulk) ---

    public Task<ApiResponse<RamReclaimAnalysisDto>> GetRamReclaimAnalysisAsync(string datacenterId, string? node = null, bool fresh = false, CancellationToken ct = default) =>
        GetAsync<RamReclaimAnalysisDto>($"/datacenters/{E(datacenterId)}/tools/ram-reclaim{RamReclaimQuery(node, fresh)}", ct);

    private static string RamReclaimQuery(string? node, bool fresh) =>
        (string.IsNullOrEmpty(node), fresh) switch
        {
            (true, false) => "",
            (true, true) => "?fresh=true",
            (false, false) => "?node=" + E(node!),
            _ => "?node=" + E(node!) + "&fresh=true"
        };

    public Task<ApiResponse<RamReclaimNodeSummaryDto>> GetRamReclaimNodeSummaryAsync(string datacenterId, string node, CancellationToken ct = default) =>
        GetAsync<RamReclaimNodeSummaryDto>($"/datacenters/{E(datacenterId)}/tools/ram-reclaim/nodes/{E(node)}", ct);

    public Task<ApiResponse<JobDto>> ApplyRamReclaimAsync(string datacenterId, RamReclaimRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/tools/ram-reclaim/apply", request, ct);

    public Task<ApiResponse<RamReclaimProgressDto>> GetRamReclaimProgressAsync(string datacenterId, string jobId, CancellationToken ct = default) =>
        GetAsync<RamReclaimProgressDto>($"/datacenters/{E(datacenterId)}/tools/ram-reclaim/runs/{E(jobId)}", ct);
}
