using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- VM page: free-form command in the web interface ---

    Task<ApiResponse<GuestCommandLimitsDto>> GetGuestCommandLimitsAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<GuestCommandResultDto>> RunGuestCommandAsync(string datacenterId, int vmId, GuestCommandRequest request, CancellationToken ct = default);
}
