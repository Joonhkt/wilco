using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Outgoing webhooks (Integrations) ---

    public Task<ApiResponse<IReadOnlyList<WebhookDto>>> GetWebhooksAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<WebhookDto>>("/webhooks", ct);

    public Task<ApiResponse<WebhookDto>> SaveWebhookAsync(string? id, WebhookRequest request, CancellationToken ct = default) =>
        id is null
            ? SendApiAsync<WebhookDto>(() => http.PostAsJsonAsync(Url("/webhooks"), request, _PostOptions, ct), ct)
            : SendApiAsync<WebhookDto>(() => http.PutAsJsonAsync(Url($"/webhooks/{E(id)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteWebhookAsync(string id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/webhooks/{E(id)}"), ct), ct);

    public Task<ApiResponse<IntegrationTestResult>> TestWebhookAsync(string? id, WebhookRequest request, CancellationToken ct = default) =>
        SendApiAsync<IntegrationTestResult>(() => http.PostAsJsonAsync(Url(id is null ? "/webhooks/test" : $"/webhooks/{E(id)}/test"), request, _PostOptions, ct), ct);
}
