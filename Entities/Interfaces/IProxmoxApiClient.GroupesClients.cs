using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Groups of the client directory linked to a client or a partner ---
    Task<ApiResponse<ClientDirectoryGroupsDto>> GetClientDirectoryGroupsAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryGroupSearchDto>> SearchClientDirectoryGroupsAsync(string query, CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryPreviewDto>> PreviewClientDirectoryGroupAsync(ClientDirectoryLinkRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryLinkDto>> LinkClientDirectoryGroupAsync(ClientDirectoryLinkRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDirectoryLinkDto>> UpdateClientDirectoryGroupAsync(string groupId, ClientDirectoryLinkRequest request, CancellationToken ct = default);
    Task<ApiResponse<bool>> UnlinkClientDirectoryGroupAsync(string groupId, CancellationToken ct = default);
}
