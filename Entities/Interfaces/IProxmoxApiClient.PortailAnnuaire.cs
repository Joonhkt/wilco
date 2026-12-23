using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Client directory of the portal: Settings › Security › Client portal ---

    Task<ApiResponse<ClientDirectoryStateDto>> GetClientDirectoryAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<ClientDirectorySubscriptionDto>>> GetClientDirectorySubscriptionsAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectorySignInAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectoryRunAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectoryRotateSecretAsync(CancellationToken ct = default);
}
