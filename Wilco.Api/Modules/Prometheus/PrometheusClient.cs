using System.Text;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>Reading of the Prometheus API (<c>/api/v1/query_range</c>, read-only).</summary>
public interface IPrometheusClient
{
    /// <summary>Address configured and valid? Without it, nothing is read.</summary>
    bool Configured { get; }

    /// <summary>Series of a query over the window; throws <see cref="PrometheusException" /> (error response, timeout, network).</summary>
    Task<IReadOnlyList<PromSeries>> QueryRangeAsync(string query, PromWindow window, CancellationToken ct);
}

/// <summary>
///     Named HTTP client of Prometheus: address, timeout and token (in the vault) from the Settings, no redirect (the token never follows), bounded
///     response. No error quotes the address or the token.
/// </summary>
internal sealed class PrometheusClient(IHttpClientFactory http, ISettingsService settings, IPrometheusKeyStore keys) : IPrometheusClient
{
    public const string ClientName = "prometheus";

    public bool Configured => PrometheusRules.BaseUrl(settings.GetText(PrometheusSettings.Url)) is not null;

    public async Task<IReadOnlyList<PromSeries>> QueryRangeAsync(string query, PromWindow window, CancellationToken ct)
    {
        var baseUrl = PrometheusRules.BaseUrl(settings.GetText(PrometheusSettings.Url)) ?? throw new PrometheusException("Adresse de Prometheus absente ou invalide");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.GetInteger(PrometheusSettings.TimeoutSeconds)));
        try
        {
            using var client = http.CreateClient(ClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, PrometheusRules.QueryRangeUrl(baseUrl, query, window));
            request.Headers.Accept.ParseAdd("application/json");
            if (await keys.GetAsync(timeout.Token) is { } token)
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            // A query error (400, 422) carries a readable JSON body; the other statuses say nothing more than their code.
            if (!response.IsSuccessStatusCode && (int)response.StatusCode is not (400 or 422))
                throw new PrometheusException($"Prometheus répond {(int)response.StatusCode}");
            await using var stream = await OutboundHttp.ReadBoundedAsync(response.Content, OutboundHttp.MaxBytes(settings), timeout.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return PrometheusRules.ParseMatrix(await reader.ReadToEndAsync(timeout.Token));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new PrometheusException("Prometheus ne répond pas dans le délai");
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
        {
            // The original message may quote the address: it is not kept.
            throw new PrometheusException("Prometheus injoignable");
        }
    }
}
