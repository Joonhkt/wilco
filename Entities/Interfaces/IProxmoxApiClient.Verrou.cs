using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- VM lock: read at the source (task holding it, or leftover lock and its cause), released with the SSH key ---
    Task<ApiResponse<GuestLockDto?>> GetGuestLockAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> UnlockGuestAsync(string datacenterId, int vmId, CancellationToken ct = default);

    // --- Background readings in progress (task banner) ---
}
