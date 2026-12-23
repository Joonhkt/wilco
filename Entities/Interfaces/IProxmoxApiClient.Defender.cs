using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- VM page: Windows Defender of a Windows VM ---

    Task<ApiResponse<GuestDefenderDto>> GetGuestDefenderAsync(string datacenterId, int vmId, CancellationToken ct = default);
    Task<ApiResponse<OperationResult>> SetGuestDefenderAsync(string datacenterId, int vmId, GuestDefenderRequest request, CancellationToken ct = default);
}
