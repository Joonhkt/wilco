using System.Net;
using System.Net.Security;
using Wilco.Api.Integrations;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Reading a firewall or a UniFi controller is impossible: readable message, without a secret.</summary>
internal sealed class ApplianceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>HTTP response of an appliance, read in full.</summary>
internal sealed record ApplianceReply(HttpStatusCode Status, string Body, IReadOnlyList<string> Cookies)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
///     HTTP calls of the Network report to the firewalls (REST API) and the UniFi controllers, read-only: named client (replaceable by
///     the tests, logs cut because a Stormshield session goes into the address), timeout per call, internal certificate accepted as an option
///     of
///     the access, cookies never shared between appliances; resolved address checked again at connection (never the loopback or a metadata
///     service), except in demo where the fake appliances run locally (not the reverse proxy: <c>guardInDemo</c>). The errors only quote
///     the appliance name and its address, never a key.
/// </summary>
internal sealed class NetworkApplianceHttp(IHttpClientFactory http, TimeProvider time, IConfiguration? configuration = null)
{
    public const string ClientName = "network-appliance";

    /// <summary>
    ///     Clients with the address checked again at connection: certificate validated, or internal certificate accepted as an option of the
    ///     access.
    /// </summary>
    public const string GuardedClientName = "network-appliance-guarded";

    public const string GuardedInsecureClientName = "network-appliance-guarded-insecure";

    public static readonly HttpRequestOptionsKey<bool> SkipTlsVerification = new("wilco.network.skip-tls");

    /// <summary>
    ///     Demo (Ui:Edition "Démo"): the only edition where an appliance can be on the loopback (fake firewalls and fake UniFi); single decision,
    ///     read by the connection here and by the input (<see cref="Entities.Validation.NetworkAccessValidator" />).
    /// </summary>
    public bool AllowsLocalAddresses { get; } = string.Equals(configuration?["Ui:Edition"], AiExplainService.DemoEdition, StringComparison.Ordinal);

    /// <summary>
    ///     Handler: normal certificate validation, unless the request is marked; no shared cookie container; redirects never
    ///     followed (credentials never sent elsewhere).
    /// </summary>
    public static HttpMessageHandler CreateHandler() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
            errors == SslPolicyErrors.None || (request.Options.TryGetValue(SkipTlsVerification, out var skip) && skip)
    };

    /// <summary>
    ///     Handler for an entered address that must never lead to the API itself (reverse proxy): like a webhook, each connection
    ///     resolves the name, refuses any address forbidden by <see cref="Entities.Services.OutboundAddressRules" /> and connects only to the
    ///     verified addresses (no DNS rebinding between input and connection); no proxy, no redirect, no cookies. The certificate
    ///     is set per handler: its connections never mix with those of the other.
    /// </summary>
    public static HttpMessageHandler CreateGuardedHandler(bool skipTls)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = (context, ct) =>
                WebhookSender.ConnectGuardedAsync(context.DnsEndPoint, (host, token) => Dns.GetHostAddressesAsync(host, token), ct)
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, errors) => errors == SslPolicyErrors.None || skipTls;
        return handler;
    }

    /// <summary>Client of a send: the appliance one, or one of the two with the address checked again.</summary>
    internal static string ClientFor(bool skipTls, bool guardAddress) =>
        !guardAddress ? ClientName : skipTls ? GuardedInsecureClientName : GuardedClientName;

    /// <summary>
    ///     Sends the request and reads the response, whatever its status; unreachable, certificate refused, local address or timeout:
    ///     <see cref="ApplianceException" />. Address checked again at connection outside demo, and even in demo with
    ///     <paramref name="guardInDemo" />.
    /// </summary>
    public async Task<ApplianceReply> SendAsync(HttpRequestMessage request, string name, bool skipTls, TimeSpan timeout, CancellationToken ct,
        bool guardInDemo = false)
    {
        request.Options.Set(SkipTlsVerification, skipTls);
        if (skipTls && request.RequestUri?.Scheme == Uri.UriSchemeHttps)
            request.Headers.ConnectionClose = true;
        using var deadline = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var where = request.RequestUri is { } uri ? $"{uri.Scheme}://{uri.Authority}" : "?";
        try
        {
            var client = http.CreateClient(ClientFor(skipTls, guardInDemo || !AllowsLocalAddresses));
            // The set timeout (up to 120 s) alone makes the deadline: otherwise the client cuts at 100 s.
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token);
            var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.Select(v => v.Split(';')[0]).ToList() : [];
            return new ApplianceReply(response.StatusCode, await response.Content.ReadAsStringAsync(linked.Token), cookies);
        }
        // Call deadline, or HTTP client timeout (100 s) reached before it when the set timeout goes beyond: cut, not cancelled.
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ApplianceException(F(Entities.Resources.Messages.Network_Firewall_Timeout, name, (int)timeout.TotalSeconds), ex);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw new ApplianceException(F(Entities.Resources.Messages.Network_Firewall_Tls, name, where), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ApplianceException(F(Entities.Resources.Messages.Network_Firewall_HttpUnreachable, name, where, ex.Message), ex);
        }
    }

    /// <summary>Readable HTTP failure: 401 / 403 (key or account refused), other statuses with their code.</summary>
    public static ApplianceException Failure(string name, ApplianceReply reply) =>
        (int)reply.Status is 401 or 403
            ? new ApplianceException(F(Entities.Resources.Messages.Network_Firewall_Unauthorized, name, (int)reply.Status))
            : new ApplianceException(F(Entities.Resources.Messages.Network_Firewall_Http, name, (int)reply.Status, reply.Status));
}
