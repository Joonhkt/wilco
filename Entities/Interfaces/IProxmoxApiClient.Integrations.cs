using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Integrations (mail, Teams, Odoo) and notification log.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<IReadOnlyList<IntegrationDto>>> GetIntegrationsAsync(CancellationToken ct = default);
    Task<ApiResponse<IntegrationDto>> SaveIntegrationAsync(IntegrationType type, IntegrationUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<IntegrationTestResult>> TestIntegrationAsync(IntegrationType type, IntegrationTestRequest request, CancellationToken ct = default);
    Task<ApiResponse<NotificationPage>> GetNotificationsAsync(NotificationQuery query, CancellationToken ct = default);

    /// <summary>Summary of the notification log over the configured period (figures of the Integrations page).</summary>
    Task<ApiResponse<NotificationSummaryDto>> GetNotificationSummaryAsync(CancellationToken ct = default);
}
