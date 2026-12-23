using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- "Change the CPU" of several VMs (Tools › VMs in bulk) ---

    public Task<ApiResponse<CpuBulkContextDto>> GetCpuBulkContextAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<CpuBulkContextDto>($"/datacenters/{E(datacenterId)}/tools/cpu-bulk", ct);

    public Task<ApiResponse<CpuBulkPreviewDto>> PreviewCpuBulkAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct = default) =>
        PostAsync<CpuBulkPreviewDto>($"/datacenters/{E(datacenterId)}/tools/cpu-bulk/preview", request, ct);

    public Task<ApiResponse<JobDto>> ApplyCpuBulkAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/tools/cpu-bulk/apply", request, ct);
}
