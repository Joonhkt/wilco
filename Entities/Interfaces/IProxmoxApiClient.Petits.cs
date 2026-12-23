using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- VM page: startup order ("Autostart" card) ---

    Task<ApiResponse<GuestStartupDto>> GetGuestStartupAsync(string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<OperationResult>> SetGuestStartupAsync(string datacenterId, int vmId, GuestStartupRequest request, CancellationToken ct = default);

    // --- My account: My SSH keys (ticked by default in New VM, Clone and Lab) ---

    Task<ApiResponse<IReadOnlyList<LaboSshKeyDto>>> GetMySshKeysAsync(CancellationToken ct = default);

    Task<ApiResponse<LaboSshKeyDto>> AddMySshKeyAsync(string line, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteMySshKeyAsync(long id, CancellationToken ct = default);
}
