using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Lock of a VM ---

    public Task<ApiResponse<GuestLockDto?>> GetGuestLockAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<GuestLockDto?>($"{Guest(datacenterId, vmId)}/lock", ct);

    public Task<ApiResponse<OperationResult>> UnlockGuestAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/unlock", new { }, ct);
}
