using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Options;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     Sends the API the HTTPS certificate served by the interface (self-signed yes/no, issuer, expiry, SHA-256 fingerprint): at startup, at
///     each change (import, "Regenerate") and when the file of a provided certificate has been renewed. On behalf of the interface (technical token
///     in Local mode, nothing in Dev mode; in Entra mode the interface has no technical token: nothing is sent). The API health check
///     relies on it: it never probes the public address. API unreachable: new attempts, more and more spaced out.
/// </summary>
internal sealed class WebCertificateReporter(WilcoCertificateStore store, WebConfigurationState configuration, IHttpClientFactory factory, IConfiguration config,
    IOptions<UiAuthenticationOptions> options, TimeProvider time, ILogger<WebCertificateReporter> logger) : BackgroundService
{
    public const string HttpClientName = "certificat-interface";

    // Technical, not adjustable: reread of the served certificate (a provided file is renewed without restart) and interval of the new attempts.
    private static readonly TimeSpan _Poll = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan _FirstRetry = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _MaxRetry = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _Wake = new(0, 1);

    /// <summary>Interface state to send; null: HTTPS outside the interface (proxy in front), nothing to say.</summary>
    internal static WebCertificateStateDto? StateOf(X509Certificate2? certificate)
    {
        if (certificate is null)
            return null;
        var (subject, issuer) = (certificate.Subject, certificate.Issuer);
        return new WebCertificateStateDto
        {
            SelfSigned = WebCertificateRules.IsSelfSigned(subject, issuer), Subject = subject, Issuer = issuer,
            NotAfter = new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero), Fingerprint = TlsCertificateProvider.Fingerprint(certificate)
        };
    }

    public override void Dispose()
    {
        _Wake.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        void Wake()
        {
            try { _Wake.Release(); }
            catch (SemaphoreFullException) { /* already woken up */ }
        }

        void WakeOnConfiguration(Entities.Services.WebConfiguration _) => Wake();

        store.Changed += Wake;
        configuration.Changed += WakeOnConfiguration;
        try
        {
            string? sent = null;
            var cleared = false;
            var retry = _FirstRetry;
            var wait = TimeSpan.Zero;
            while (!stoppingToken.IsCancellationRequested)
            {
                await _Wake.WaitAsync(wait, stoppingToken);
                // TLS proxy in front (setting): the interface serves no certificate to the browser, nothing to say.
                var servesHttps = configuration.Current.ServesHttps;
                var state = StateOf(servesHttps ? store.Current : null);
                var next = WebCertificateRules.NextReport(servesHttps, state, sent, cleared);
                if (next == WebCertificateReport.Wait)
                {
                    wait = _Poll;
                    continue;
                }

                // Sending the state, or (the interface no longer serves HTTPS) forgetting the one the API keeps: otherwise the "self-signed" check would remain.
                if (await SendAsync(next == WebCertificateReport.Send ? state : null, stoppingToken))
                    (sent, cleared, retry, wait) = (state?.Fingerprint, state is null, _FirstRetry, _Poll);
                else
                    (retry, wait) = (TimeSpan.FromTicks(Math.Min(retry.Ticks * 2, _MaxRetry.Ticks)), retry);
            }
        }
        catch (OperationCanceledException)
        {
            // Interface shutdown.
        }
        finally
        {
            store.Changed -= Wake;
            configuration.Changed -= WakeOnConfiguration;
        }
    }

    /// <summary>
    ///     <paramref name="state" /> null: the state kept by the API is cleared. True: nothing to send again (sent, or no technical token, or final
    ///     401/403 refusal: a right the interface does not have does not come by retrying, and each refusal would be one more audit line).
    /// </summary>
    internal async Task<bool> SendAsync(WebCertificateStateDto? state, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(state is null ? HttpMethod.Delete : HttpMethod.Put, ApiBase.Of(config) + "/web-certificate")
        {
            Content = state is null ? null : JsonContent.Create(state)
        };
        if (LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey) is { } key)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                LocalApiTokens.ForWeb(key, time));
        else
        {
            // Without a signing key (Dev mode, or Entra: no technical token) the API refuses the call: do not make it.
            logger.LogInformation("Certificat de l'interface non transmis : pas de jeton technique en mode {Mode}", options.Value.Mode);
            return true;
        }

        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return true;
            logger.LogWarning("Certificat de l'interface refusé par l'API ({Status})", (int)response.StatusCode);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return true;
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogDebug(ex, "API injoignable, certificat de l'interface à retransmettre");
        }

        return false;
    }
}
