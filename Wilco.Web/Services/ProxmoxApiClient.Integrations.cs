using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

/// <summary>Integrations (mail, Teams, Odoo) and notification log.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<IReadOnlyList<IntegrationDto>>> GetIntegrationsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<IntegrationDto>>("/integrations", ct);

    public Task<ApiResponse<IntegrationDto>> SaveIntegrationAsync(IntegrationType type, IntegrationUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<IntegrationDto>(() => http.PutAsJsonAsync(Url($"/integrations/{type}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<IntegrationTestResult>> TestIntegrationAsync(IntegrationType type, IntegrationTestRequest request, CancellationToken ct = default) =>
        PostAsync<IntegrationTestResult>($"/integrations/{type}/test", request, ct);

    public Task<ApiResponse<NotificationPage>> GetNotificationsAsync(NotificationQuery query, CancellationToken ct = default) =>
        GetAsync<NotificationPage>("/notifications" + NotificationQueryString(query), ct);

    public Task<ApiResponse<NotificationSummaryDto>> GetNotificationSummaryAsync(CancellationToken ct = default) =>
        GetAsync<NotificationSummaryDto>("/notifications/summary", ct);

    private static string NotificationQueryString(NotificationQuery query)
    {
        var parts = new List<string>();

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                parts.Add($"{key}={E(value)}");
        }

        Add("channel", query.Channel?.ToString());
        Add("status", query.Status?.ToString());
        // Multiple-choice filters: one repeated parameter per checked value.
        foreach (var channel in query.Channels ?? [])
            Add("channels", channel.ToString());
        foreach (var status in query.Statuses ?? [])
            Add("statuses", status.ToString());
        Add("from", query.From?.ToString("O", CultureInfo.InvariantCulture));
        Add("to", query.To?.ToString("O", CultureInfo.InvariantCulture));
        Add("search", query.Search);
        Add("before", query.Before?.ToString(CultureInfo.InvariantCulture));
        Add("pageSize", query.PageSize.ToString(CultureInfo.InvariantCulture));
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }
}
