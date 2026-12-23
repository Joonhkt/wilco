using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Settings › Notifications: where each event goes.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<NotificationRulesDto>> GetNotificationRulesAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationPendingDto>> GetNotificationPendingAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationRulesDto>> SaveNotificationRulesAsync(NotificationRulesUpdate update, CancellationToken ct = default);
}
