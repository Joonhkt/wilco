using Entities.Models;

namespace Wilco.Services;

/// <summary>Header bell: the person's panel, read marks, followed families (My account).</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<BellDto>> GetBellAsync(CancellationToken ct = default) => GetAsync<BellDto>("/bell", ct);

    public Task<ApiResponse<bool>> MarkBellReadAsync(BellReadRequest request, CancellationToken ct = default) => PostAsync<bool>("/bell/read", request, ct);

    public Task<ApiResponse<BellDto>> MarkBellAllReadAsync(BellReadAllRequest request, CancellationToken ct = default) =>
        PostAsync<BellDto>("/bell/read-all", request, ct);

    public Task<ApiResponse<IReadOnlyList<BellFamilyDto>>> GetBellFamiliesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<BellFamilyDto>>("/bell/families", ct);

    public Task<ApiResponse<IReadOnlyList<BellFamilyDto>>> SetBellFamiliesAsync(BellFamiliesRequest request, CancellationToken ct = default) =>
        PutAsync<IReadOnlyList<BellFamilyDto>>("/bell/families", request, ct);

    public Task<ApiResponse<NotificationChoicesDto>> GetNotificationChoicesAsync(CancellationToken ct = default) =>
        GetAsync<NotificationChoicesDto>("/bell/choices", ct);

    public Task<ApiResponse<NotificationChoicesDto>> SetNotificationChoicesAsync(NotificationChoicesRequest request, CancellationToken ct = default) =>
        PutAsync<NotificationChoicesDto>("/bell/choices", request, ct);

    public Task<ApiResponse<NotificationChoicesDto>> ResetNotificationChoicesAsync(CancellationToken ct = default) =>
        SendApiAsync<NotificationChoicesDto>(() => http.DeleteAsync(Url("/bell/choices"), ct), ct);

    public Task<ApiResponse<NotificationDestinationsDto>> GetNotificationDestinationsAsync(CancellationToken ct = default) =>
        GetAsync<NotificationDestinationsDto>("/bell/destinations", ct);

    public Task<ApiResponse<NotificationDestinationsDto>> SetMyWebhookAsync(PersonalWebhookRequest request, CancellationToken ct = default) =>
        PutAsync<NotificationDestinationsDto>("/bell/destinations/webhook", request, ct);

    public Task<ApiResponse<NotificationDestinationsDto>> LinkMyTeamsAsync(CancellationToken ct = default) =>
        PutAsync<NotificationDestinationsDto>("/bell/destinations/teams", new { }, ct);

    public Task<ApiResponse<NotificationDestinationsDto>> RemoveNotificationDestinationAsync(NotificationRoute route, CancellationToken ct = default) =>
        SendApiAsync<NotificationDestinationsDto>(() => http.DeleteAsync(Url($"/bell/destinations/{route.ToString().ToLowerInvariant()}"), ct), ct);

    public Task<ApiResponse<IntegrationTestResult>> TestNotificationDestinationAsync(NotificationRoute route, CancellationToken ct = default) =>
        PostAsync<IntegrationTestResult>($"/bell/destinations/{route.ToString().ToLowerInvariant()}/test", new { }, ct);

    public Task<ApiResponse<NotificationChoicesDto>> GetRoleNotificationsAsync(string roleId, CancellationToken ct = default) =>
        GetAsync<NotificationChoicesDto>($"/rights/roles/{E(roleId)}/notifications", ct);

    public Task<ApiResponse<NotificationChoicesDto>> SetRoleNotificationsAsync(string roleId, NotificationChoicesRequest request, CancellationToken ct = default) =>
        PutAsync<NotificationChoicesDto>($"/rights/roles/{E(roleId)}/notifications", request, ct);
}
