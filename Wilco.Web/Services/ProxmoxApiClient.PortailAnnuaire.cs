using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Directory of the portal clients ---

    public Task<ApiResponse<ClientDirectoryStateDto>> GetClientDirectoryAsync(CancellationToken ct = default) =>
        GetAsync<ClientDirectoryStateDto>("/portail/annuaire", ct);

    public Task<ApiResponse<IReadOnlyList<ClientDirectorySubscriptionDto>>> GetClientDirectorySubscriptionsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientDirectorySubscriptionDto>>("/portail/annuaire/subscriptions", ct);

    public Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectorySignInAsync(CancellationToken ct = default) =>
        SendApiAsync<ClientDirectoryStateDto>(() => http.PostAsync(Url("/portail/annuaire/signin"), null, ct), ct);

    public Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectoryRunAsync(CancellationToken ct = default) =>
        SendApiAsync<ClientDirectoryStateDto>(() => http.PostAsync(Url("/portail/annuaire/run"), null, ct), ct);

    public Task<ApiResponse<ClientDirectoryStateDto>> ClientDirectoryRotateSecretAsync(CancellationToken ct = default) =>
        SendApiAsync<ClientDirectoryStateDto>(() => http.PostAsync(Url("/portail/annuaire/secret/rotate"), null, ct), ct);
}
