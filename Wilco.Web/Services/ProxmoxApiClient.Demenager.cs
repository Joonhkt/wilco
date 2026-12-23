using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Move ---

    public Task<ApiResponse<RelocationPlanDto>> GetRelocationPlanAsync(RelocationPlanRequest request, CancellationToken ct = default) =>
        PostAsync<RelocationPlanDto>("/relocations/plan", request, ct);

    public Task<ApiResponse<RelocationCheckDto>> CheckRelocationAsync(RelocationIpCheckRequest request, CancellationToken ct = default) =>
        PostAsync<RelocationCheckDto>("/relocations/check", request, ct);

    public Task<ApiResponse<JobDto>> RelocateAsync(RelocateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/relocations", request, ct);

    public Task<ApiResponse<IReadOnlyList<RelocationDto>>> GetRelocationsOfJobAsync(string jobId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<RelocationDto>>($"/relocations/job/{E(jobId)}", ct);

    public Task<ApiResponse<JobDto>> AnswerRelocationAsync(string jobId, int stepIndex, bool resume, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/relocations/job/{E(jobId)}/steps/{stepIndex.ToString(System.Globalization.CultureInfo.InvariantCulture)}/answer",
            new RelocationAnswerRequest { Resume = resume }, ct);

    public Task<ApiResponse<IReadOnlyList<RelocationDto>>> GetKeptRelocationsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<RelocationDto>>("/relocations/kept", ct);

    public Task<ApiResponse<IReadOnlyList<RelocationDto>>> KeepRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default) =>
        PostAsync<IReadOnlyList<RelocationDto>>("/relocations/keep", request, ct);

    public Task<ApiResponse<JobDto>> DeleteKeptRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/relocations/delete-kept", request, ct);

    public Task<ApiResponse<JobDto>> ReturnRelocationsAsync(RelocationIdsRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/relocations/return", request, ct);
}
