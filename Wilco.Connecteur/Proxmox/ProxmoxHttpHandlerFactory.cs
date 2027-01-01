using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Connecteur.Proxmox;

/// <summary>Fingerprint of the certificate presented by the server, taken during the TLS handshake.</summary>
public sealed class CertificateCapture
{
    public string? Fingerprint { get; set; }

    /// <summary>Issuer of the presented certificate ("Accept the new fingerprint", Certificates).</summary>
    public string? Issuer { get; set; }

    /// <summary>End of validity of the presented certificate.</summary>
    public DateTimeOffset? NotAfter { get; set; }

    /// <summary>
    ///     Certificate recognized by the container's authorities, host name included (Let's Encrypt or equivalent, renewed on its own):
    ///     judged like the standard verification, whatever the test mode (CA, fingerprint).
    /// </summary>
    public bool PubliclyTrusted { get; set; }

    /// <summary>Verdict of the standard verification (system authorities and host name): no error.</summary>
    public static bool IsPubliclyTrusted(SslPolicyErrors errors) => errors == SslPolicyErrors.None;
}

/// <summary>Factory of the HTTP handler of a datacenter (injection point of the integration tests).</summary>
public interface IProxmoxHttpHandlerFactory
{
    /// <summary>
    ///     HTTP handler of the datacenter: the same TLS policy for all its entry URLs (main and fallbacks). <paramref name="connect" />:
    ///     opening of each TCP connection (addresses resolved and verified at that moment), otherwise the system's.
    /// </summary>
    HttpMessageHandler Create(ProxmoxConnection connection, CertificateCapture? capture = null, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null);

    /// <summary>
    ///     WebSocket to Proxmox (vncwebsocket), with the token and the TLS policy of the datacenter. Only other path to Proxmox than
    ///     <c>ProxmoxClient</c>, each use opened with the single-use session of a POST that went through the arming
    ///     veto: the console of a VM (<c>Hubs/ConsoleRelay</c> relay, after a vncproxy), the shell of a node (<c>Hubs/NodeShellRelay</c>
    ///     relay, after a termproxy without command) and the update of a node through its
    ///     terminal (<c>NodeUpgradeRunner</c>, after a termproxy cmd=upgrade).
    /// </summary>
    Task<System.Net.WebSockets.WebSocket> ConnectWebSocketAsync(ProxmoxConnection connection, Uri uri, CancellationToken ct);
}

/// <summary>
///     TLS policy per datacenter:
///     1. pinned CA (cluster CA) → every certificate it signed is accepted: any node, renewed certificate
///        (see <see cref="TlsTrust" /> for the host name);
///     2. otherwise pinned SHA-256 fingerprint → only this certificate is accepted (case of a node's self-signed certificate);
///     3. otherwise standard verification (system authorities), also for a datacenter saved with "do not verify" (VerifyTls = false):
///        the token never goes to a server that nothing recognises.
/// </summary>
/// <param name="settings">Connector settings.</param>
/// <param name="defaultConnect">
///     Guarded connection of the saved clients (core: entered addresses checked again at each connection, DNS rebinding included; null in demo and
///     in the remote connector, whose datacenters come from its local file).
/// </param>
internal sealed class ProxmoxHttpHandlerFactory(IConnecteurSettings settings, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? defaultConnect = null)
    : IProxmoxHttpHandlerFactory
{
    public HttpMessageHandler Create(ProxmoxConnection connection, CertificateCapture? capture = null, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null)
    {
        connect ??= defaultConnect;
        // CA read once per HTTP client, not at each handshake.
        var pinned = PinnedCas(connection);
        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            // The Proxmox API never redirects: a redirect is not followed (token never sent elsewhere).
            AllowAutoRedirect = false,
            // With fallback URLs, a node that does not accept the connection quickly is left for the next one (a healthy node
            // answers in a few milliseconds); the call's timeout covers all attempts.
            ConnectTimeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(connection.FallbackUrls.Count > 0
                ? ProxmoxSettings.FallbackConnectTimeoutSeconds
                : ProxmoxSettings.ConnectTimeoutSeconds))),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            // Guarded connection: without proxy, otherwise the proxy would resolve the name and the guard would only see the proxy's address.
            UseProxy = connect is null,
            ConnectCallback = connect is null ? null : (context, ct) => connect(context.DnsEndPoint, ct),
            SslOptions = new SslClientAuthenticationOptions
            {
                // The host reached (main door, fallback URL or cluster member) chooses the expected fingerprint.
                RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                    Validate(connection, pinned, certificate, pinned is null ? [] : TlsTrust.Presented(chain), errors, capture,
                        (sender as SslStream)?.TargetHostName)
            }
        };
    }

    public async Task<System.Net.WebSockets.WebSocket> ConnectWebSocketAsync(ProxmoxConnection connection, Uri uri, CancellationToken ct)
    {
        var pinned = PinnedCas(connection);
        var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", connection.AuthorizationHeader);
        socket.Options.AddSubProtocol("binary");
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            ValidateSocket(connection, pinned, certificate, chain, errors, uri);
        try
        {
            await socket.ConnectAsync(uri, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Pinned CAs of the datacenter (null outside CA mode). An unreadable PEM gives an empty list: everything is then refused.</summary>
    internal static X509Certificate2Collection? PinnedCas(ProxmoxConnection connection) =>
        string.IsNullOrWhiteSpace(connection.TlsCaCertificate) ? null
        : CaCertificatePem.TryRead(connection.TlsCaCertificate, out var certificates, out _) ? certificates
        : [];

    /// <summary>Certificate check of a WebSocket: the host actually reached chooses the fingerprint (entry node stopped: a cluster member).</summary>
    internal static bool ValidateSocket(ProxmoxConnection connection, X509Certificate2Collection? pinned, X509Certificate? certificate, X509Chain? chain,
        SslPolicyErrors errors, Uri uri) =>
        Validate(connection, pinned, certificate, pinned is null || chain is null ? [] : TlsTrust.Presented(chain), errors, null, uri.Host);

    internal static bool Validate(ProxmoxConnection connection, X509Certificate? certificate, SslPolicyErrors errors, CertificateCapture? capture) =>
        Validate(connection, PinnedCas(connection), certificate, [], errors, capture);

    internal static bool Validate(ProxmoxConnection connection, X509Certificate2Collection? pinned, X509Certificate? certificate,
        IReadOnlyList<X509Certificate2> presented, SslPolicyErrors errors, CertificateCapture? capture, string? host = null)
    {
        var fingerprint = certificate is null ? null : Fingerprint(certificate);
        capture?.Fingerprint = fingerprint;
        if (capture is not null && certificate is not null)
        {
            capture.Issuer = certificate.Issuer;
            capture.NotAfter = certificate is X509Certificate2 typed2 ? new DateTimeOffset(typed2.NotAfter.ToUniversalTime(), TimeSpan.Zero) : null;
        }

        capture?.PubliclyTrusted = certificate is not null && CertificateCapture.IsPubliclyTrusted(errors);

        if (!string.IsNullOrWhiteSpace(connection.TlsCaCertificate))
        {
            if (certificate is null || pinned is not { Count: > 0 })
                return false;
            if (certificate is X509Certificate2 typed)
                return TlsTrust.ChainsToPinnedCa(typed, presented, pinned);
            using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return TlsTrust.ChainsToPinnedCa(loaded, presented, pinned);
        }

        if (!string.IsNullOrEmpty(connection.TlsFingerprint))
        {
            var expected = EntryDoorRules.ExpectedFingerprint(host, connection.TlsFingerprint, connection.MemberFingerprints);
            return fingerprint is not null && string.Equals(fingerprint, expected, StringComparison.OrdinalIgnoreCase);
        }

        return errors == SslPolicyErrors.None;
    }

    /// <summary>SHA-256 of the certificate, in the format of the Proxmox interface ("AA:BB:…").</summary>
    internal static string Fingerprint(X509Certificate certificate) => CaCertificatePem.Fingerprint(certificate.GetRawCertData());
}
