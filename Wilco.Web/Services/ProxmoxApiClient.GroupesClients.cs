using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Groups of the clients' directory (Permissions › Linked groups) ---

    public Task<ApiResponse<ClientDirectoryGroupsDto>> GetClientDirectoryGroupsAsync(CancellationToken ct = default) =>
        GetAsync<ClientDirectoryGroupsDto>("/rights/client-groups", ct);

    public Task<ApiResponse<ClientDirectoryGroupSearchDto>> SearchClientDirectoryGroupsAsync(string query, CancellationToken ct = default) =>
        GetAsync<ClientDirectoryGroupSearchDto>($"/rights/client-groups/search?q={Uri.EscapeDataString(query)}", ct);

    public Task<ApiResponse<ClientDirectoryPreviewDto>> PreviewClientDirectoryGroupAsync(ClientDirectoryLinkRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDirectoryPreviewDto>("/rights/client-groups/preview", request, ct);

    public Task<ApiResponse<ClientDirectoryLinkDto>> LinkClientDirectoryGroupAsync(ClientDirectoryLinkRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDirectoryLinkDto>("/rights/client-groups", request, ct);

    public Task<ApiResponse<ClientDirectoryLinkDto>> UpdateClientDirectoryGroupAsync(string groupId, ClientDirectoryLinkRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClientDirectoryLinkDto>(() => http.PutAsJsonAsync(Url($"/rights/client-groups/{E(groupId)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> UnlinkClientDirectoryGroupAsync(string groupId, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/rights/client-groups/{E(groupId)}"), ct), ct);
}
