using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Grafana;

/// <summary>HTTP calls to Grafana: never to Proxmox. Address and timeout come from the Settings, the token from the vault; it appears in no message.</summary>
public interface IGrafanaClient
{
    /// <summary>Is Grafana configured (valid address)?</summary>
    bool IsConfigured { get; }

    /// <summary>Version of the dashboard in Grafana, <c>null</c> if it is missing there. Throws <see cref="HttpRequestException" /> (refusal,
    /// unreachable) or <see cref="TimeoutException" />.</summary>
    Task<long?> ReadVersionAsync(string uid, CancellationToken ct);

    /// <summary>Creates the "Wilco" folder if it is missing.</summary>
    Task EnsureFolderAsync(CancellationToken ct);

    /// <summary>Pushes a dashboard into the folder (replaces the one with the same identifier); returns its new version.</summary>
    Task<long> PushAsync(string dashboardJson, CancellationToken ct);
}

internal sealed class GrafanaClient(IHttpClientFactory http, ISettingsService settings, IGrafanaTokenStore tokens) : IGrafanaClient
{
    public const string HttpClientName = "grafana";

    public bool IsConfigured => LokiRules.SecureBaseAddress(settings.GetText(GrafanaSettings.Url)) is not null;

    public async Task<long?> ReadVersionAsync(string uid, CancellationToken ct)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "api/dashboards/uid/" + Uri.EscapeDataString(uid), null, ct, allowNotFound: true);
        return status == HttpStatusCode.NotFound ? null : Version(body);
    }

    public async Task EnsureFolderAsync(CancellationToken ct)
    {
        var (status, _) = await SendAsync(HttpMethod.Get, "api/folders/" + ObservabiliteRules.GrafanaFolderUid, null, ct, allowNotFound: true);
        if (status == HttpStatusCode.NotFound)
            await SendAsync(HttpMethod.Post, "api/folders",
                new JsonObject { ["uid"] = ObservabiliteRules.GrafanaFolderUid, ["title"] = ObservabiliteRules.GrafanaFolderTitle }.ToJsonString(), ct);
    }

    public async Task<long> PushAsync(string dashboardJson, CancellationToken ct)
    {
        var dashboard = JsonNode.Parse(dashboardJson)!.AsObject();
        dashboard["id"] = null;
        var payload = new JsonObject
        {
            ["dashboard"] = dashboard,
            ["folderUid"] = ObservabiliteRules.GrafanaFolderUid,
            ["overwrite"] = true,
            ["message"] = $"Poussé par {AppIdentity.Name}"
        };
        var (_, body) = await SendAsync(HttpMethod.Post, "api/dashboards/db", payload.ToJsonString(), ct);
        return Version(body) ?? throw new HttpRequestException(F(Messages.Grafana_Error_Unreadable));
    }

    private static long? Version(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("dashboard", out var dashboard))
                root = dashboard;
            return root.TryGetProperty("version", out var version) && version.TryGetInt64(out var number) ? number : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpMethod method, string relative, string? json, CancellationToken ct, bool allowNotFound = false)
    {
        var baseAddress = LokiRules.SecureBaseAddress(settings.GetText(GrafanaSettings.Url))
                          ?? throw new InvalidOperationException(F(Messages.Grafana_Error_NotHttps));
        var token = await tokens.GetAsync(ct) ?? throw new HttpRequestException(F(Messages.Grafana_Error_NoToken));
        using var request = new HttpRequestMessage(method, new Uri(baseAddress, relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(GrafanaSettings.TimeoutSeconds), 2, 120)));
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode && !(allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
                throw new HttpRequestException(F(Messages.Grafana_Error_Status, (int)response.StatusCode));
            await using var stream = await OutboundHttp.ReadBoundedAsync(response.Content, OutboundHttp.MaxBytes(settings), timeout.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return (response.StatusCode, await reader.ReadToEndAsync(timeout.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(F(Messages.Grafana_Error_Timeout));
        }
    }
}
