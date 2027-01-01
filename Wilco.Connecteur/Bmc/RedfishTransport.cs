using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Connecteur.Coffre;
using static Entities.Localization.Text;

namespace Wilco.Connecteur.Bmc;

/// <summary>Management card unreachable, account refused, unreadable response or refusal: readable message, without secret.</summary>
public sealed class RedfishException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>HTTP status returned by the card; null: no response (network, timeout, certificate).</summary>
    public HttpStatusCode? Status { get; init; }

    /// <summary>The IPMI presents a different certificate from the retained one: never a new attempt.</summary>
    public bool CertificateChanged { get; init; }

    /// <summary>Fingerprint presented by the card when <see cref="CertificateChanged" /> (noted by the core for Health).</summary>
    public string? Presented { get; init; }
}

/// <summary>
///     Card to reach (seen from the connector): node (messages), Redfish root, account, reference of its password in the vault (or value entered
///     for a test, read by the transport only) and retained fingerprint.
/// </summary>
public sealed record RedfishCible(string Node, Uri Root, string Username, MotDePasseCarte Password, string? Fingerprint)
{
    /// <summary>Never the password, not even in a log.</summary>
    public override string ToString() => $"{nameof(RedfishCible)} {{ Node = {Node}, Root = {Root}, Username = {Username}, Password = *** }}";
}

/// <summary>Response of the card: status, JSON body if any, Location header resolved under the root, presented fingerprint (HTTPS).</summary>
public sealed record RedfishEnvoi(HttpStatusCode Status, JsonElement? Body, Uri? Location, string? Presented);

/// <summary>
///     Redfish (DMTF) transport of the connector (no request to a BMC outside <c>Wilco.Connecteur</c>):
///     Basic authentication, OData-Version 4.0 header, named HTTP client <see cref="ClientName" /> (handler <see cref="CreateHandler" />,
///     the tests plug it into the fake Redfish), timeout per call and internal certificate accepted according to the Settings, redirects never
///     followed, resources outside the root refused. Public reads; an action (POST) only comes from
///     <see cref="Zone.ConnecteurLocal" />, after the veto of a signed order. Errors only quote the node and the card address.
/// </summary>
public sealed class RedfishTransport(IHttpClientFactory http, IConnecteurSettings settings, TimeProvider time, ICoffreSecrets? coffre = null)
{
    public const string ClientName = "redfish";

    public static readonly HttpRequestOptionsKey<bool> AcceptInternalCertificate = new("wilco.redfish.internal-certificate");

    /// <summary>Retained fingerprint of the targeted IPMI: another certificate is refused during the handshake, before the password is sent.</summary>
    public static readonly HttpRequestOptionsKey<string?> PinnedCertificate = new("wilco.redfish.pinned-certificate");

    /// <summary>Fingerprint presented by the IPMI, noted by the handshake (retained at first contact, or reported if it changed).</summary>
    public static readonly HttpRequestOptionsKey<StrongBox<string?>> PresentedCertificate = new("wilco.redfish.presented-certificate");

    /// <summary>
    ///     Handler: retained fingerprint identical (if there is one), and certificate recognized or internal if the request allows it; no cookies;
    ///     no redirect followed. The check is done in the TLS handshake: if refused, no request (therefore no password) leaves.
    ///     Every connection goes through the common guard of outbound traffic (<see cref="OutboundAddressRules.ConnectGuardedAsync" />: addresses
    ///     resolved and checked again, DNS rebinding included): never loopback, a link-local or metadata address, where the password would go.
    /// </summary>
    /// <param name="allowsLocalAddresses">Demo only (fake cards on loopback): direct connection.</param>
    public static HttpMessageHandler CreateHandler(bool allowsLocalAddresses = false) => new HandshakePerRequest(allowsLocalAddresses);

    /// <summary>
    ///     One connection per request: the TLS callback only receives the TLS stream, never the request; a connection of its own is what ties
    ///     the certificate seen to the fingerprint retained for this card.
    /// </summary>
    private sealed class HandshakePerRequest(bool allowsLocalAddresses) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var invoker = new HttpMessageInvoker(ConnectionOf(request, allowsLocalAddresses));
            var response = await invoker.SendAsync(request, cancellationToken);
            try
            {
                // Read before the connection closes with its handler.
                await response.Content.LoadIntoBufferAsync(cancellationToken);
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
    }

    private static SocketsHttpHandler ConnectionOf(HttpRequestMessage request, bool allowsLocalAddresses)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = allowsLocalAddresses,
            ConnectCallback = allowsLocalAddresses ? null : (context, ct) =>
                OutboundAddressRules.ConnectGuardedAsync(context.DnsEndPoint, (host, token) => Dns.GetHostAddressesAsync(host, token), ct)
        };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            var presented = certificate is null ? null : IpmiCertificateRules.Fingerprint(certificate.GetRawCertData());
            if (request.Options.TryGetValue(PresentedCertificate, out var box))
                box.Value = presented;
            request.Options.TryGetValue(PinnedCertificate, out var pinned);
            request.Options.TryGetValue(AcceptInternalCertificate, out var accept);
            return IpmiCertificateRules.Accepts(pinned, presented, errors == SslPolicyErrors.None, accept);
        };
        return handler;
    }

    /// <summary>Resource under the card root (path "/redfish/v1/…" or card URL), otherwise refusal.</summary>
    public static Uri Resolve(RedfishCible cible, string path) =>
        NodeHardwareRules.Resolve(cible.Root, path) ?? throw new RedfishException(F(Messages.Hardware_Unreadable, cible.Node, path));

    /// <summary>Read (GET) of a resource; one attempt, new attempts are decided by the caller.</summary>
    public Task<RedfishEnvoi> GetAsync(RedfishCible cible, Uri uri, CancellationToken ct) => SendAsync(cible, HttpMethod.Get, uri, null, ct);

    /// <summary>Action (POST): only called by the connector, after the veto of the signed order.</summary>
    internal Task<RedfishEnvoi> PostAsync(RedfishCible cible, Uri uri, string json, CancellationToken ct) => SendAsync(cible, HttpMethod.Post, uri, json, ct);

    private async Task<RedfishEnvoi> SendAsync(RedfishCible cible, HttpMethod method, Uri uri, string? json, CancellationToken ct)
    {
        // Password read from the connector's vault (never received from the core); absent: refusal without contacting the card.
        var password = cible.Password.Resoudre(coffre) ?? throw new RedfishException(F(Messages.Hardware_NoPasswordInVault, cible.Node));
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{cible.Username}:{password}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("OData-Version", "4.0");
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Options.Set(AcceptInternalCertificate, settings.GetBoolean(MaterielSettings.AcceptInternalCertificate));
        request.Options.Set(PinnedCertificate, cible.Fingerprint);
        var presented = new StrongBox<string?>();
        request.Options.Set(PresentedCertificate, presented);
        // Never a reused connection in HTTPS: each request redoes the handshake, hence the fingerprint check.
        if (uri.Scheme == Uri.UriSchemeHttps)
            request.Headers.ConnectionClose = true;
        var seconds = (int)Math.Max(1, settings.GetInteger(MaterielSettings.CallSeconds));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(seconds), time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var where = $"{uri.Scheme}://{uri.Authority}";
        try
        {
            var client = http.CreateClient(ClientName);
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, linked.Token);
            var text = await response.Content.ReadAsStringAsync(linked.Token);
            var body = Parse(text);
            if (!response.IsSuccessStatusCode)
                throw Failure(cible, where, response.StatusCode, body);
            var location = response.Headers.Location is { } loc
                ? NodeHardwareRules.Resolve(cible.Root, loc.IsAbsoluteUri ? loc.ToString() : loc.OriginalString)
                : null;
            return new RedfishEnvoi(response.StatusCode, body, location, presented.Value);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new RedfishException(F(Messages.Hardware_Timeout, cible.Node, seconds), ex);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError
                                              && IpmiCertificateRules.Changed(cible.Fingerprint, presented.Value))
        {
            // Other certificate: refused in the handshake, the password did not leave; noted by the core for Health (step 3).
            throw new RedfishException(F(Messages.Hardware_CertificateChanged, cible.Node, where), ex) { CertificateChanged = true, Presented = presented.Value };
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw new RedfishException(F(Messages.Hardware_Tls, cible.Node, where), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new RedfishException(F(Messages.Hardware_Unreachable, cible.Node, where, ex.Message), ex);
        }
    }

    private static JsonElement? Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Refusal of the card: account refused (401, 403), otherwise the status and the Redfish message (@Message.ExtendedInfo,
    /// error.message).</summary>
    private static RedfishException Failure(RedfishCible cible, string where, HttpStatusCode status, JsonElement? body) =>
        (int)status is 401 or 403
            ? new RedfishException(F(Messages.Hardware_Unauthorized, cible.Node, where)) { Status = status }
            : new RedfishException(F(Messages.Hardware_Http, cible.Node, (int)status, RedfishJson.ErrorMessage(body) ?? status.ToString())) { Status = status };
}
