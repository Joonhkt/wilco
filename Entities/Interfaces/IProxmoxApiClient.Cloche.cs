using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Header bell: the person's panel, read marks, followed families (My account).</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<BellDto>> GetBellAsync(CancellationToken ct = default);
    Task<ApiResponse<bool>> MarkBellReadAsync(BellReadRequest request, CancellationToken ct = default);
    Task<ApiResponse<BellDto>> MarkBellAllReadAsync(BellReadAllRequest request, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<BellFamilyDto>>> GetBellFamiliesAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<BellFamilyDto>>> SetBellFamiliesAsync(BellFamiliesRequest request, CancellationToken ct = default);

    // Notifications per channel: my family × channel choices, my destinations, a role's defaults.
    Task<ApiResponse<NotificationChoicesDto>> GetNotificationChoicesAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationChoicesDto>> SetNotificationChoicesAsync(NotificationChoicesRequest request, CancellationToken ct = default);
    Task<ApiResponse<NotificationChoicesDto>> ResetNotificationChoicesAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationDestinationsDto>> GetNotificationDestinationsAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationDestinationsDto>> SetMyWebhookAsync(PersonalWebhookRequest request, CancellationToken ct = default);
    Task<ApiResponse<NotificationDestinationsDto>> LinkMyTeamsAsync(CancellationToken ct = default);
    Task<ApiResponse<NotificationDestinationsDto>> RemoveNotificationDestinationAsync(NotificationRoute route, CancellationToken ct = default);
    Task<ApiResponse<IntegrationTestResult>> TestNotificationDestinationAsync(NotificationRoute route, CancellationToken ct = default);
    Task<ApiResponse<NotificationChoicesDto>> GetRoleNotificationsAsync(string roleId, CancellationToken ct = default);
    Task<ApiResponse<NotificationChoicesDto>> SetRoleNotificationsAsync(string roleId, NotificationChoicesRequest request, CancellationToken ct = default);
}
