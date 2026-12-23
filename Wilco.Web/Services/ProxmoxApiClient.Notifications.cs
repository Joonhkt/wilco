using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Settings › Notifications ---

    public Task<ApiResponse<NotificationRulesDto>> GetNotificationRulesAsync(CancellationToken ct = default) =>
        GetAsync<NotificationRulesDto>("/notification-rules", ct);

    public Task<ApiResponse<NotificationPendingDto>> GetNotificationPendingAsync(CancellationToken ct = default) =>
        GetAsync<NotificationPendingDto>("/notification-rules/pending", ct);

    public Task<ApiResponse<NotificationRulesDto>> SaveNotificationRulesAsync(NotificationRulesUpdate update, CancellationToken ct = default) =>
        SendApiAsync<NotificationRulesDto>(() => http.PutAsJsonAsync(Url("/notification-rules"), update, _PostOptions, ct), ct);
}
