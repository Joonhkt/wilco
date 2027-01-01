using System.Net;
using System.Net.Security;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Connectors;

/// <summary>HTTP response of a connector, read in full: status and body.</summary>
internal sealed record ConnectorReply(HttpStatusCode Status, string Body)
{
    public bool IsSuccess => (int)Status is >= 200 and < 300;
}

/// <summary>
///     HTTP calls of the connectors (Semaphore, Guacamole, Uptime Kuma): named client (replaceable by the tests), adjustable timeout
///     (<see cref="ConnectorsSettings.TimeoutSeconds" />), internal certificate accepted as an option of the integration, failures turned into
///     readable <see cref="ApiException" />. The messages only quote the configured base URL, never a token or a password.
/// </summary>
internal sealed class ConnectorHttp(IHttpClientFactory http, ISettingsService settings, TimeProvider time)
{
    public const string SemaphoreClient = "semaphore";
    public const string GuacamoleClient = "guacamole";
    public const string UptimeKumaClient = "uptimekuma";
    public const string GatusClient = "gatus";
    public const string TerrakubeClient = "terrakube";

    /// <summary>Request option read by the certificate validation: true = unrecognized certificate accepted (integration setting).</summary>
    public static readonly HttpRequestOptionsKey<bool> SkipTlsVerification = new("wilco.connector.skip-tls");

    /// <summary>SHA-256 fingerprint of the certificate served by the interface, the only unrecognized certificate accepted by the test.</summary>
    public static readonly HttpRequestOptionsKey<string?> OwnFingerprint = new("wilco.public-address.own-certificate");

    /// <summary>Verdict on the presented certificate, written by the validation for the test message.</summary>
    public static readonly HttpRequestOptionsKey<ProbeCertificate> CertificateVerdict = new("wilco.public-address.certificate");

    /// <summary>
    ///     Handler of the test: certificate recognized by the system, or exactly the one this wilco serves (its internal self-signed one,
    ///     same fingerprint); any other is refused, never "without verifying". Redirects are never followed.
    /// </summary>
    public static HttpMessageHandler CreatePinnedHandler() => new HttpClientHandler
    {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = (request, certificate, chain, errors) =>
        {
            var own = request.Options.TryGetValue(OwnFingerprint, out var pinned) ? pinned : null;
            var flags = chain?.ChainStatus.Aggregate(default(System.Security.Cryptography.X509Certificates.X509ChainStatusFlags), (all, s) => all | s.Status) ?? default;
            var presented = certificate is null ? null : TlsPlan.FormatFingerprint(certificate.GetCertHash(System.Security.Cryptography.HashAlgorithmName.SHA256));
            var verdict = PublicAddressRules.Certificate(errors, flags, presented, own);
            request.Options.Set(CertificateVerdict, verdict);
            return PublicAddressRules.Accepts(verdict);
        }
    };

    private const int MaxDetails = 2000;

    /// <summary>
    ///     Refused host of an integration: loopback, "localhost" or metadata (<see cref="OutboundAddressRules.IsForbiddenHost(string?)" />),
    ///     except an exact name from the list of allowed hosts (<paramref name="allowList" />).
    /// </summary>
    public static bool IsForbiddenTarget(string? host, string? allowList) =>
        OutboundAddressRules.IsForbiddenHost(host) && !OutboundAddressRules.IsAllowedInternal(host, allowList);

    /// <summary>Timeout of a call, read again on each call (a change on the Settings page applies immediately).</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(settings.GetInteger(ConnectorsSettings.TimeoutSeconds));

    /// <summary>
    ///     HTTP handler of the connectors: normal certificate validation, except for a request marked
    ///     <see cref="SkipTlsVerification" /> ("Do not verify the certificate" option of the integration, with its connections apart). Redirects
    ///     are never followed: the API key (X-API-Key…) is not sent again to another address. Each connection resolves the name and refuses
    ///     loopback or metadata like a webhook (<see cref="WebhookSender.ConnectGuardedAsync" />), except for an allowed host
    ///     (<paramref name="allowList" />, read again on each connection); no proxy.
    /// </summary>
    /// <param name="allowList">List of allowed hosts (Settings › Vulnerabilities).</param>
    /// <param name="resolve">DNS resolver (replaceable by the tests).</param>
    public static HttpMessageHandler CreateHandler(Func<string?> allowList, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) =>
        new GuardedHandler(Guarded(false, allowList, resolve), Guarded(true, allowList, resolve));

    private static SocketsHttpHandler Guarded(bool skipTls, Func<string?> allowList, Func<string, CancellationToken, Task<IPAddress[]>>? resolve)
    {
        var lookup = resolve ?? ((host, token) => Dns.GetHostAddressesAsync(host, token));
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ConnectCallback = (context, ct) =>
                WebhookSender.ConnectGuardedAsync(context.DnsEndPoint, lookup, ct, host => OutboundAddressRules.IsAllowedInternal(host, allowList()))
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, errors) => errors == SslPolicyErrors.None || skipTls;
        return handler;
    }

    /// <summary>Routes a request to the verified connections or to the "without verifying the certificate" ones, never mixed.</summary>
    internal sealed class GuardedHandler : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _Verified;
        private readonly HttpMessageInvoker _Unverified;

        public GuardedHandler(SocketsHttpHandler verified, SocketsHttpHandler unverified)
        {
            Handlers = [verified, unverified];
            _Verified = new HttpMessageInvoker(verified);
            _Unverified = new HttpMessageInvoker(unverified);
        }

        /// <summary>Verified then unverified handlers (tests).</summary>
        internal IReadOnlyList<SocketsHttpHandler> Handlers { get; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            (request.Options.TryGetValue(SkipTlsVerification, out var skip) && skip ? _Unverified : _Verified).SendAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _Verified.Dispose();
                _Unverified.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>
    ///     Sends the request and reads the response, whatever its status. Service unreachable, certificate refused or timeout exceeded:
    ///     <see cref="ApiException.ConnectorUnavailable" />.
    /// </summary>
    /// <param name="client">Named client (<see cref="SemaphoreClient" />…).</param>
    /// <param name="label">Readable name of the service, for the messages.</param>
    /// <param name="integration">Settings: base URL (quoted in the messages) and certificate option.</param>
    /// <param name="request">Request (disposed by the caller).</param>
    /// <param name="ct">Cancellation from the caller.</param>
    public async Task<ConnectorReply> SendAsync(string client, string label, IntegrationSettings integration, HttpRequestMessage request, CancellationToken ct)
    {
        // Outbound guard: never loopback, "localhost" or metadata, except for an allowed host (Settings › Vulnerabilities).
        if (request.RequestUri is { } target && IsForbiddenTarget(target.Host, settings.GetText(FaillesSettings.InternalHosts)))
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Unreachable, label, integration.Url, F(Messages.Error_Outbound_Forbidden, target.Host)));
        request.Options.Set(SkipTlsVerification, integration.Options.SkipTlsVerification);
        // The certificate is only verified when a connection is opened, and the connections of a host are reused: a connection
        // opened without verification is closed after the response, so that a call that requires it (option unchecked, other settings tested)
        // never picks it up.
        if (integration.Options.SkipTlsVerification && request.RequestUri?.Scheme == Uri.UriSchemeHttps)
            request.Headers.ConnectionClose = true;
        var timeout = Timeout;
        using var deadline = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            using var response = await http.CreateClient(client).SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token);
            return new ConnectorReply(response.StatusCode, await response.Content.ReadAsStringAsync(linked.Token));
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Timeout, label, (int)timeout.TotalSeconds), ex.GetType().Name, answerLost: true);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Tls, label, integration.Url), Details(ex));
        }
        catch (HttpRequestException ex)
        {
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Unreachable, label, integration.Url, ex.Message), Details(ex), answerLost: !NeverSent(ex));
        }
    }

    /// <summary>Did the request never leave (name unknown, connection not opened)? Any other cut leaves the service free to have received it.</summary>
    private static bool NeverSent(HttpRequestException ex) => ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
        or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError or HttpRequestError.VersionNegotiationError or HttpRequestError.UserAuthenticationError;

    /// <summary>
    ///     Does the service answer at the configured address? Call to a public endpoint (<paramref name="path" />, without account or token): successful
    ///     response whose body is indeed that of the service (<paramref name="recognized" />: an HTML page served for any address by
    ///     the application or a proxy does not count), otherwise the translated failure (404, or unexpected body: the address does not lead to the service).
    /// </summary>
    public async Task<IntegrationTestResult> ReachAsync(string client, string label, IntegrationSettings integration, string path,
        Func<string, bool> recognized, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint(integration, path));
        var reply = await SendAsync(client, label, integration, request, ct);
        if (!reply.IsSuccess)
            throw Failure(label, reply, null, null, withBody: false);
        return recognized(reply.Body)
            ? new IntegrationTestResult { Success = true, Message = F(Messages.Connector_Test_Reachable, label) }
            : throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_NotTheService, label));
    }

    /// <summary>Body of Semaphore's <c>/api/ping</c>: "pong".</summary>
    public static bool IsPong(string body) => string.Equals(body.Trim(), "pong", StringComparison.OrdinalIgnoreCase);

    /// <summary>JSON body of an object (carrying <paramref name="property" />, if given): response of an API, not an HTML page.</summary>
    public static bool IsJsonObject(string body, string? property = null)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object && (property is null || document.RootElement.TryGetProperty(property, out _));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    ///     Translated HTTP failure: 401 (authentication refused), 403 (account rights), 404 (the object described by <paramref name="resource" />,
    ///     or the URL itself if no object is involved), 400 / 409 / 422 (request refused, with the service's reason), other statuses.
    /// </summary>
    /// <param name="label">Readable name of the service.</param>
    /// <param name="reply">Failed response.</param>
    /// <param name="resource">Requested object ("project no. 3"), null for a basic call (a 404 then points to a wrong URL).</param>
    /// <param name="reason">Reason read from the response body, if there is one.</param>
    /// <param name="withBody">Attach the body to the technical details: not by default (a test does not read what a service answers), never for a response that could carry a token.</param>
    public static ApiException Failure(string label, ConnectorReply reply, string? resource, string? reason, bool withBody = false)
    {
        var code = (int)reply.Status;
        var details = withBody ? Truncate(reply.Body) : null;
        var readable = string.IsNullOrWhiteSpace(reason) ? reply.Status.ToString() : reason.Trim();
        return code switch
        {
            401 => ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Unauthorized, label, code), details),
            403 => ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Forbidden, label, resource ?? label), details),
            404 when resource is null => ApiException.ConnectorUnavailable(F(Messages.Error_Connector_BadUrl, label), details),
            404 => ApiException.NotFound(F(Messages.Error_Connector_NotFound, label, resource)),
            400 or 409 or 422 => ApiException.BadRequest(F(Messages.Error_Connector_Rejected, label, readable), details),
            _ => ApiException.ConnectorUnavailable(F(Messages.Error_Connector_Http, label, code, readable), details)
        };
    }

    /// <summary>Reading a successful response: an unreadable body (not the expected JSON) becomes "unreadable response".</summary>
    public static T Parse<T>(string label, ConnectorReply reply, Func<string, T> parse, bool withBody = false)
    {
        try
        {
            return parse(reply.Body);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or ArgumentException)
        {
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_InvalidResponse, label),
                withBody ? $"{ex.GetType().Name} : {ex.Message}\n{Truncate(reply.Body)}" : ex.GetType().Name);
        }
    }

    /// <summary>
    ///     Settings usable by a connector: never saved, disabled or incomplete (undecryptable secret included) →
    ///     <see cref="ApiException.ConnectorNotConfigured" />, with what needs to be done.
    /// </summary>
    public static IntegrationSettings Ready(IntegrationSettings integration, string label) =>
        integration switch
        {
            { UpdatedAt: null } => throw ApiException.ConnectorNotConfigured(F(Messages.Error_Connector_NotConfigured, label)),
            { Enabled: false } => throw ApiException.ConnectorNotConfigured(F(Messages.Error_Connector_Disabled, label)),
            { IsComplete: false } => throw ApiException.ConnectorNotConfigured(F(Messages.Error_Connector_Incomplete, label)),
            _ => integration
        };

    /// <summary>URL of an endpoint of the service's API: configured base URL (path included), then the given path ("/api/projects").</summary>
    public static Uri Endpoint(IntegrationSettings integration, string path) => new(integration.Url.Trim().TrimEnd('/') + path, UriKind.Absolute);

    public static string Truncate(string? value) => value is null ? "" : value.Length <= MaxDetails ? value : value[..MaxDetails] + "\n[…]";

    private static string Details(HttpRequestException ex) =>
        ex.InnerException is { } inner ? $"{ex.GetType().Name} : {ex.Message} — {inner.GetType().Name} : {inner.Message}" : $"{ex.GetType().Name} : {ex.Message}";
}
