using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Package updates in VMs ---

    public Task<ApiResponse<GuestPackagesPlanDto>> PlanGuestPackagesAsync(GuestPackagesPlanRequest request, CancellationToken ct = default) =>
        PostAsync<GuestPackagesPlanDto>("/guest-packages/plan", request, ct);

    public Task<ApiResponse<JobDto>> StartGuestPackagesAsync(GuestPackagesRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/guest-packages", request, ct);

    public Task<ApiResponse<GuestPackagesStateDto>> GetGuestPackagesStateAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestPackagesStateDto>($"{Guest(datacenterId, vmId)}/packages", ct);

    public Task<ApiResponse<GuestPackagesJobDto>> GetGuestPackagesJobAsync(string jobId, CancellationToken ct = default) =>
        GetAsync<GuestPackagesJobDto>($"/guest-packages/jobs/{E(jobId)}", ct);

    public Task<ApiResponse<JobDto>> DeleteGuestPackagesSnapshotsAsync(string jobId, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/guest-packages/jobs/{E(jobId)}/snapshots/delete", new { }, ct);

    public Task<ApiResponse<SnapshotAutoDto>> CancelSnapshotAutoDeleteAsync(long id, CancellationToken ct = default) =>
        PostAsync<SnapshotAutoDto>($"/guest-packages/snapshot-auto/{id}/cancel", new { }, ct);
}
