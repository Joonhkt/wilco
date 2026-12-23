using System.Net;
using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Windows vulnerability database (MSRC, Microsoft's public CVRF API, without a key): list of the monthly documents, document of a month
///     reduced to Windows systems. Behind an interface: a fake one in demo and tests.
/// </summary>
public interface IMsrcClient
{
    /// <summary>Monthly security documents, from the most recent to the oldest. Failure: <see cref="VulnerabilitySourceException" />.</summary>
    Task<IReadOnlyList<MsrcUpdate>> UpdatesAsync(CancellationToken ct);

    /// <summary>Document of a month ("2026-Oct") reduced to Windows systems; null if MSRC does not know it.</summary>
    Task<MsrcDocument?> DocumentAsync(string id, CancellationToken ct);
}

/// <summary>
///     MSRC through its API (Settings › Vulnerabilities: MSRC database): /cvrf/v3.0/updates, /cvrf/v3.0/cvrf/{id} in JSON; timeout of
///     "Vulnerabilities: database timeout" (a recent month weighs about 25 MB, read as a stream).
/// </summary>
internal sealed class MsrcClient(IHttpClientFactory http, ISettingsService settings) : IMsrcClient
{
    public const string ClientName = "msrc";

    public async Task<IReadOnlyList<MsrcUpdate>> UpdatesAsync(CancellationToken ct)
    {
        using var client = http.CreateClient(ClientName);
        using var request = Request("cvrf/v3.0/updates");
        var json = await VulnerabilityHttp.SendAsync(client, request, settings, false, ct) ?? "";
        try
        {
            return MsrcRules.ParseUpdates(json);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new VulnerabilitySourceException(Messages.Vulnerabilities_Unreadable, ex);
        }
    }

    public async Task<MsrcDocument?> DocumentAsync(string id, CancellationToken ct)
    {
        using var client = http.CreateClient(ClientName);
        using var request = Request($"cvrf/v3.0/cvrf/{Uri.EscapeDataString(id)}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.GetInteger(FaillesSettings.TimeoutSeconds), 2, 300)));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            if (!response.IsSuccessStatusCode)
                throw new VulnerabilitySourceException(F(Messages.Vulnerabilities_Http, (int)response.StatusCode));
            // Read as a stream: the cap on external responses (Settings › Security) applies here too, MaxResponseContentBufferSize does not set it.
            await using var stream = await OutboundHttp.ReadBoundedAsync(response.Content, OutboundHttp.MaxBytes(settings), timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            return MsrcRules.ParseDocument(document.RootElement);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new VulnerabilitySourceException(Messages.Vulnerabilities_Timeout, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // IOException: connection cut while reading the body (read as a stream), not an HttpRequestException.
            throw new VulnerabilitySourceException(Messages.Vulnerabilities_Unreachable, ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new VulnerabilitySourceException(Messages.Vulnerabilities_Unreadable, ex);
        }
    }

    private HttpRequestMessage Request(string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, VulnerabilityHttp.Url(settings, FaillesSettings.MsrcUrl, path));
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }
}
