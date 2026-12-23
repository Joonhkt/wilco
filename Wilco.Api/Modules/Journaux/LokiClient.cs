using System.Net.Http.Headers;
using System.Text;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Modules.Journaux;

/// <summary>HTTP calls to Loki: never to Proxmox. Address, tenant, authentication and timeout come from the Settings, the secret from the vault.</summary>
public interface ILokiClient
{
    /// <summary>Is Loki configured (valid address)?</summary>
    bool IsConfigured { get; }

    /// <summary>JSON body of <c>query_range</c>. Throws <see cref="HttpRequestException" /> (non-2xx status, unreachable), <see cref="TimeoutException" /> or <see cref="InvalidOperationException" /> (response too large).</summary>
    Task<string> QueryRangeAsync(string queryString, CancellationToken ct);

    /// <summary>Reading of the labels (checks address, tenant and login): <c>null</c> if Loki answers, otherwise the reason.</summary>
    Task<string?> TestAsync(CancellationToken ct);
}

internal sealed class LokiClient(IHttpClientFactory http, ISettingsService settings, ILokiCredentialStore credential) : ILokiClient
{
    public const string HttpClientName = "loki";

    public bool IsConfigured => Entities.Services.LokiRules.BaseAddress(settings.GetText(LokiSettings.Url)) is not null;

    public Task<string> QueryRangeAsync(string queryString, CancellationToken ct) => GetAsync("loki/api/v1/query_range?" + queryString, ct);

    public async Task<string?> TestAsync(CancellationToken ct)
    {
        try
        {
            await GetAsync("loki/api/v1/labels", ct);
            return null;
        }
        // Unreachable address: the system's reason (in English) only as detail, the sentence in the UI language.
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                                                  or HttpRequestError.SecureConnectionError)
        {
            return F(Messages.Loki_Error_Unreachable, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or InvalidOperationException)
        {
            return ex.Message;
        }
    }

    private async Task<string> GetAsync(string relative, CancellationToken ct)
    {
        var baseAddress = Entities.Services.LokiRules.BaseAddress(settings.GetText(LokiSettings.Url))
                          ?? throw new InvalidOperationException(F(Messages.Loki_Error_NotSet));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseAddress, relative));
        if (settings.GetText(LokiSettings.OrgId).Trim() is { Length: > 0 } org)
            request.Headers.TryAddWithoutValidation("X-Scope-OrgID", org);
        var mode = settings.GetText(LokiSettings.Auth);
        if (mode is "basic" or "bearer")
        {
            var secret = await credential.GetAsync(ct) ?? throw new HttpRequestException(F(Messages.Loki_Error_NoCredential));
            request.Headers.Authorization = mode == "bearer"
                ? new AuthenticationHeaderValue("Bearer", secret)
                : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.GetText(LokiSettings.Username)}:{secret}")));
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(LokiSettings.TimeoutSeconds), 2, 60)));
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(F(Messages.Loki_Error_Status, (int)response.StatusCode));
            await using var stream = await OutboundHttp.ReadBoundedAsync(response.Content, OutboundHttp.MaxBytes(settings), timeout.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return await reader.ReadToEndAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(F(Messages.Loki_Error_Timeout));
        }
    }
}
