using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- "Change the CPU" of several VMs (Tools › VMs in bulk) ---
    Task<ApiResponse<CpuBulkContextDto>> GetCpuBulkContextAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<CpuBulkPreviewDto>> PreviewCpuBulkAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> ApplyCpuBulkAsync(string datacenterId, CpuBulkRequest request, CancellationToken ct = default);
}
