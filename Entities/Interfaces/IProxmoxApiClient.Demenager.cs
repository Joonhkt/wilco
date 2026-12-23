using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Relocate: VM to another datacenter, VMs kept stopped and their reminder ---

    Task<ApiResponse<RelocationPlanDto>> GetRelocationPlanAsync(RelocationPlanRequest request, CancellationToken ct = default);
    Task<ApiResponse<RelocationCheckDto>> CheckRelocationAsync(RelocationIpCheckRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> RelocateAsync(RelocateRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<RelocationDto>>> GetRelocationsOfJobAsync(string jobId, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> AnswerRelocationAsync(string jobId, int stepIndex, bool resume, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<RelocationDto>>> GetKeptRelocationsAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<RelocationDto>>> KeepRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> DeleteKeptRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default);
    Task<ApiResponse<JobDto>> ReturnRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default);
}
