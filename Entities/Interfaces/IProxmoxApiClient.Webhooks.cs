using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Outgoing webhooks (Integrations) ---

    /// <summary>Declared webhooks, without address or secret.</summary>
    Task<ApiResponse<IReadOnlyList<WebhookDto>>> GetWebhooksAsync(CancellationToken ct = default);

    /// <summary>Saves (<paramref name="id" /> null: new) a webhook; empty address or secret: the saved ones are kept.</summary>
    Task<ApiResponse<WebhookDto>> SaveWebhookAsync(string? id, WebhookRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteWebhookAsync(string id, CancellationToken ct = default);

    /// <summary>"Send a test" with the form values (<paramref name="id" />: if empty, those of the saved webhook).</summary>
    Task<ApiResponse<IntegrationTestResult>> TestWebhookAsync(string? id, WebhookRequest request, CancellationToken ct = default);
}
