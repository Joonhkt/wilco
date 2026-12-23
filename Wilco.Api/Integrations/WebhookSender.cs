using System.Net;
using System.Net.Sockets;
using System.Text;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Integrations;

/// <summary>Settings of a send: timeout of each try, retries and pause between two ("notifications.webhook.*" settings).</summary>
internal sealed record WebhookRetryPolicy(TimeSpan Timeout, int Retries, TimeSpan Pause)
{
    /// <summary>Longest duration of a send, all tries included (bounds the channel in the log).</summary>
    public TimeSpan Total => Timeout * (Retries + 1) + Pause * Retries + TimeSpan.FromSeconds(1);

    /// <summary>A single try, without pause: a manual "Send a test" returns its response right away; real sends keep their retries.</summary>
    public WebhookRetryPolicy Once() => this with { Retries = 0, Pause = TimeSpan.Zero };

    /// <summary>Settings read from the settings (bounded by the catalog).</summary>
    public static WebhookRetryPolicy From(ISettingsService settings) => new(
        TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(NotificationsSettings.WebhookTimeoutSeconds))),
        (int)Math.Clamp(settings.GetInteger(NotificationsSettings.WebhookRetries), 0, 10),
        TimeSpan.FromSeconds(Math.Max(0, settings.GetInteger(NotificationsSettings.WebhookPauseSeconds))));
}

/// <summary>POST of an outgoing webhook, signed, with retries.</summary>
public interface IWebhookSender
{
    /// <summary>
    ///     Sends the payload; number of tries made. <see cref="IntegrationException" /> after the last failure (the message only quotes
    ///     the host, never the full address which often carries a token).
    /// </summary>
    /// <param name="url">Webhook address.</param>
    /// <param name="secret">Signing secret (null: unsigned payload).</param>
    /// <param name="eventId">Event identifier.</param>
    /// <param name="body">Payload to send.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="retry">False (manual test): a single try, without retry.</param>
    /// <param name="delivery">Delivery identifier (X-Wilco-Delivery header, the same on each attempt); null: generated here.</param>
    /// <param name="personal">Personal webhook (My account): separate client, where each connection refuses any internal address (unless the host is allowed).</param>
    Task<int> SendAsync(string url, string? secret, string eventId, string body, CancellationToken ct, bool retry = true, string? delivery = null, bool personal = false);
}

/// <summary>Named HTTP client "webhook", replaceable by the tests; tries bounded by the configured timeout, refusals (4xx) not retried.</summary>
internal sealed class WebhookSender(IHttpClientFactory http, ISettingsService settings, TimeProvider time, ILogger<WebhookSender> logger) : IWebhookSender
{
    public const string HttpClientName = "webhook";

    /// <summary>Named client of the personal webhooks (My account): stricter connection guard than that of the administrator's webhooks.</summary>
    public const string PersonalHttpClientName = "webhook-personal";

    /// <summary>
    ///     Handler for outbound calls to a typed-in address (webhooks, and Teams which reuses it): each connection resolves the name, refuses any address
    ///     forbidden by <see cref="OutboundAddressRules" /> and connects only to the verified addresses (no DNS rebinding between the
    ///     check and the connection, redirects included); no proxy, which would bypass the check.
    /// </summary>
    public static HttpMessageHandler CreateGuardedHandler() => Guarded(followRedirects: true);

    /// <summary>
    ///     Same guard, redirects never followed: for an outbound call that carries a secret in its body (login and API key of
    ///     Odoo's JSON-RPC), which a 307 or 308 redirect would send as is to another address.
    /// </summary>
    public static HttpMessageHandler CreateGuardedHandlerWithoutRedirect() => Guarded(followRedirects: false);

    /// <summary>
    ///     Same guard for an address that the demo puts on the loopback (fake OpenID provider, fake maps): that of
    ///     <see cref="EndpointUrlRules.ConnectGuard" />, on each connection; only the demo does without it.
    /// </summary>
    internal static SocketsHttpHandler CreateEndpointHandler(EndpointUrlRules urls, bool followRedirects)
    {
        ArgumentNullException.ThrowIfNull(urls);
        var guard = urls.ConnectGuard;
        return new SocketsHttpHandler
        {
            UseProxy = guard is null,
            AllowAutoRedirect = followRedirects,
            ConnectCallback = guard is null ? null : (context, ct) => guard(context.DnsEndPoint, ct)
        };
    }

    /// <summary>
    ///     Same guard for the vulnerability databases: a host from <paramref name="allowedInternal" /> (setting
    ///     <c>operations.failles.hotes-internes</c>, re-read on each connection; fake services of the demo) is reached without it.
    /// </summary>
    public static HttpMessageHandler CreateFeedHandler(Func<string, bool> allowedInternal) => CreateFeedHandler(allowedInternal, HttpClient.DefaultProxy);

    /// <summary>
    ///     Vulnerability database behind a system proxy (HTTP_PROXY / HTTPS_PROXY): the TCP connection goes to the proxy, so the guard checks
    ///     the destination address before each send and each redirect (followed by hand); without a proxy for the address, the connection guard applies too.
    /// </summary>
    internal static HttpMessageHandler CreateFeedHandler(Func<string, bool> allowedInternal, IWebProxy? proxy)
    {
        var inner = new SocketsHttpHandler
        {
            UseProxy = proxy is not null,
            Proxy = proxy,
            AllowAutoRedirect = false,
            ConnectCallback = (context, ct) =>
            {
                var target = context.InitialRequestMessage.RequestUri;
                if (proxy is not null && target is not null && !proxy.IsBypassed(target))
                    return ConnectPlainAsync(context.DnsEndPoint, ct); // destination already checked by FeedGuardHandler; here only the proxy
                return ConnectFeedAsync(context.DnsEndPoint, (host, token) => Dns.GetHostAddressesAsync(host, token), allowedInternal, ct);
            }
        };
        return new FeedGuardHandler(inner, (host, token) => ResolveFeedAsync(host, (h, t) => Dns.GetHostAddressesAsync(h, t), allowedInternal, token));
    }

    private static async ValueTask<Stream> ConnectPlainAsync(DnsEndPoint endPoint, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endPoint, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Checks the host of each request then follows the redirects (5 at most), rechecking each hop.</summary>
    internal sealed class FeedGuardHandler(HttpMessageHandler inner, Func<string, CancellationToken, Task<IPAddress[]>> check) : DelegatingHandler(inner)
    {
        private const int MaxRedirects = 5;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            for (var hop = 0;; hop++)
            {
                if (request.RequestUri is { } uri)
                    await check(uri.Host, ct);
                var response = await base.SendAsync(request, ct);
                if (hop >= MaxRedirects || (int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
                    return response;
                var next = location.IsAbsoluteUri ? location : new Uri(request.RequestUri!, location);
                response.Dispose();
                var follow = new HttpRequestMessage(request.Method is { Method: "POST" } && (int)response.StatusCode is 301 or 302 or 303 ? HttpMethod.Get : request.Method, next);
                foreach (var h in request.Headers)
                    follow.Headers.TryAddWithoutValidation(h.Key, h.Value);
                request = follow;
            }
        }
    }

    private static async ValueTask<Stream> ConnectFeedAsync(DnsEndPoint endPoint, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<string, bool> allowedInternal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        var addresses = await ResolveFeedAsync(endPoint.Host, resolve, allowedInternal, ct);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Addresses of a vulnerability database: <see cref="OutboundAddressRules.ResolveFeedAsync" />.</summary>
    internal static Task<IPAddress[]> ResolveFeedAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<string, bool> allowedInternal,
        CancellationToken ct) => OutboundAddressRules.ResolveFeedAsync(host, resolve, allowedInternal, ct);

    private static SocketsHttpHandler Guarded(bool followRedirects) => new()
    {
        UseProxy = false,
        AllowAutoRedirect = followRedirects,
        ConnectCallback = (context, ct) => ConnectGuardedAsync(context.DnsEndPoint, (host, token) => Dns.GetHostAddressesAsync(host, token), ct)
    };

    /// <summary>Guarded connection: <see cref="OutboundAddressRules.ConnectGuardedAsync" /> (common rule, shared with the connector).</summary>
    internal static ValueTask<Stream> ConnectGuardedAsync(DnsEndPoint endPoint, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken ct, Func<string, bool>? allowedInternal = null) => OutboundAddressRules.ConnectGuardedAsync(endPoint, resolve, ct, allowedInternal);

    /// <summary>Adresses permises : <see cref="OutboundAddressRules.ResolveAllowedAsync" />.</summary>
    internal static Task<IPAddress[]> ResolveAllowedAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct) =>
        OutboundAddressRules.ResolveAllowedAsync(host, resolve, ct);

    /// <summary>
    ///     Addresses of a personal webhook at connection: none internal (private, CGNAT, link-local), unless an exact host from the allowed list
    ///     (<see cref="OutboundAddressRules.IsAllowedPersonalAddresses" />); these are the addresses actually resolved for this connection,
    ///     so a second resolution or a redirect to an internal name is refused like the typed input.
    /// </summary>
    internal static async Task<IPAddress[]> ResolvePersonalAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, string? allowList, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var bare = host.Trim('[', ']');
        var addresses = IPAddress.TryParse(bare, out var literal) ? [literal] : await resolve(bare, ct).WaitAsync(ct);
        if (!OutboundAddressRules.IsAllowedPersonalAddresses(bare, addresses, allowList))
            throw new HttpRequestException(F(Messages.Error_Outbound_Forbidden, bare));
        return addresses;
    }

    /// <summary>Handler of the personal webhooks (My account): redirects followed, each connection checked by <see cref="ResolvePersonalAsync" />, no proxy.</summary>
    public static HttpMessageHandler CreatePersonalHandler(Func<string?> allowList) => new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = true,
        ConnectCallback = async (context, ct) =>
            await ConnectAddressesAsync(await ResolvePersonalAsync(context.DnsEndPoint.Host, (host, token) => Dns.GetHostAddressesAsync(host, token), allowList(), ct),
                context.DnsEndPoint.Port, ct)
    };

    /// <summary>TCP connection to already verified addresses.</summary>
    internal static async ValueTask<Stream> ConnectAddressesAsync(IPAddress[] addresses, int port, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<int> SendAsync(string url, string? secret, string eventId, string body, CancellationToken ct, bool retry = true, string? delivery = null, bool personal = false)
    {
        var host = WebhookPayload.Host(url);
        var signature = WebhookPayload.Signature(secret, body);
        var rules = retry ? WebhookRetryPolicy.From(settings) : WebhookRetryPolicy.From(settings).Once();
        var client = http.CreateClient(personal ? PersonalHttpClientName : HttpClientName);
        delivery ??= WebhookPayload.NewDeliveryId();
        for (var attempt = 1;; attempt++)
        {
            HttpStatusCode? status = null;
            IntegrationException failure;
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(rules.Timeout);
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                request.Headers.TryAddWithoutValidation(WebhookPayload.EventHeader, eventId);
                request.Headers.TryAddWithoutValidation(WebhookPayload.DeliveryHeader, delivery);
                var timestamp = WebhookPayload.Timestamp(time.GetUtcNow());
                request.Headers.TryAddWithoutValidation(WebhookPayload.TimestampHeader, timestamp);
                if (signature is not null)
                {
                    request.Headers.TryAddWithoutValidation(WebhookPayload.SignatureHeader, signature);
                    request.Headers.TryAddWithoutValidation(WebhookPayload.SignatureV1Header, WebhookPayload.SignatureV1(secret, timestamp, body));
                }
                try
                {
                    using var response = await client.SendAsync(request, cts.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        logger.LogInformation("Webhook {Event} accepté par {Host} ({Attempt} essai(s))", eventId, host, attempt);
                        return attempt;
                    }

                    status = response.StatusCode;
                    var raw = await response.Content.ReadAsStringAsync(cts.Token);
                    logger.LogWarning("Webhook {Event} refusé par {Host} (HTTP {Status}) : {Body}", eventId, host, (int)response.StatusCode,
                        IntegrationException.BodyForLog(raw));
                    failure = new IntegrationException(
                        F(Messages.Error_Webhook_Refused, host, (int)response.StatusCode, response.ReasonPhrase),
                        IntegrationException.ResponseSummary((int)response.StatusCode, response.ReasonPhrase, raw.Length));
                }
                catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
                {
                    var reason = ex is OperationCanceledException
                        ? F(Messages.Error_Integration_Timeout, (int)rules.Timeout.TotalSeconds)
                        : ex.Message;
                    failure = new IntegrationException(F(Messages.Error_Webhook_Unreachable, host, reason),
                        ex.GetType().Name + " : " + ex.Message);
                }
            }

            if (attempt > rules.Retries || !WebhookPayload.ShouldRetry(status))
            {
                throw attempt == 1
                    ? failure
                    : new IntegrationException(F(Messages.Error_Webhook_Attempts, failure.Message, attempt),
                        failure.TechnicalDetails);
            }

            logger.LogInformation("Webhook {Event} vers {Host} : essai {Attempt} en échec, nouvel essai dans {Pause}", eventId, host, attempt, rules.Pause);
            await Task.Delay(rules.Pause, time, ct);
        }
    }
}
