using System.Net;
using System.Net.Sockets;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Integrations;

namespace Wilco.Api.Services;

/// <summary>
///     URL of a datacenter or of a PBS server: http only in the demo (fake Proxmox), otherwise the token would travel in clear text. Same
///     signal as the network appliances (<see cref="NetworkApplianceHttp.AllowsLocalAddresses" />, Ui:Edition "Démo"). An access point already
///     saved with http is still read; only modifying it requires https.
///     Guard of entered addresses (test or saving of a datacenter, a PBS, a management card, a directory, a UniFi
///     controller): the wilco server never connects, with the entered credentials, to its loopback, an unspecified, link-local
///     or cloud metadata address (<see cref="OutboundAddressRules" />), except in the demo (fake Proxmox, fake directory, fake cards on
///     the loopback). The private network stays allowed. wilco's internal addresses (tunnel, connectors) never go through here. Loopback
///     allowed outside the demo only by the startup option <see cref="OutboundAddressRules.LoopbackOption" /> (never link-local).
/// </summary>
/// <remarks><paramref name="resolve" /> and <paramref name="allowsLocalAddresses" />: replaced by the tests only (a single signal otherwise).</remarks>
internal sealed class EndpointUrlRules(bool allowsPlainHttp, Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null, bool? allowsLocalAddresses = null)
{
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _Resolve = resolve ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));

    public bool AllowsPlainHttp { get; } = allowsPlainHttp;

    /// <summary>Loopback and link-local allowed (demo only).</summary>
    public bool AllowsLocalAddresses { get; } = allowsLocalAddresses ?? allowsPlainHttp;

    /// <summary>
    ///     Entered host refused before any connection (400 "Address refused"): written in a forbidden form (127.1, 0x7f000001,
    ///     ::ffff:127.0.0.1, localhost, metadata name) or resolved to a single forbidden address; a name not found passes (the connection
    ///     will say "unreachable").
    /// </summary>
    public async Task EnsureHostAllowedAsync(string? host, CancellationToken ct)
    {
        if (AllowsLocalAddresses)
            return;
        var bare = (host ?? "").Trim().Trim('[', ']');
        var loopback = OutboundAddressRules.LoopbackAllowed;
        if (OutboundAddressRules.IsForbiddenHost(bare, loopback))
            throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
        if (IPAddress.TryParse(bare, out _))
            return;
        IPAddress[] addresses;
        try
        {
            addresses = await _Resolve(bare, ct).WaitAsync(ct);
        }
        catch (SocketException)
        {
            return;
        }

        if (addresses.Any(a => OutboundAddressRules.IsForbidden(a, loopback)))
            throw ApiException.Validation(Messages.Validation_Webhook_Forbidden);
    }

    /// <summary>Resolved address allowed (rechecked at the connection by a client that resolves the name itself).</summary>
    public bool IsAllowed(IPAddress address) => AllowsLocalAddresses || !OutboundAddressRules.IsForbidden(address, OutboundAddressRules.LoopbackAllowed);

    /// <summary>Host of each entered URL (main and fallback) checked by <see cref="EnsureHostAllowedAsync" />.</summary>
    public async Task EnsureUrlsAllowedAsync(IEnumerable<string> urls, CancellationToken ct)
    {
        foreach (var url in urls)
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
                await EnsureHostAllowedAsync(uri.Host, ct);
    }

    /// <summary>
    ///     Addresses of an entered host reached outside HTTP (SSH, port trial): resolved only once and all checked like
    ///     <see cref="ConnectGuard" />; the caller connects to these addresses, never through a second resolution. A forbidden one (or none):
    ///     <see cref="HttpRequestException" /> (address refused). In the demo: resolved without verification.
    /// </summary>
    public async Task<IPAddress[]> ResolveAllowedAsync(string host, CancellationToken ct)
    {
        var bare = host.Trim().Trim('[', ']');
        if (!AllowsLocalAddresses)
            return await WebhookSender.ResolveAllowedAsync(bare, _Resolve, ct);
        return IPAddress.TryParse(bare, out var literal) ? [literal] : await _Resolve(bare, ct).WaitAsync(ct);
    }

    /// <summary>
    ///     TCP connection of a test client: addresses resolved and rechecked at each connection (against DNS rebinding), like the PBS
    ///     fingerprint; null in the demo (direct connection).
    /// </summary>
    public Func<DnsEndPoint, CancellationToken, ValueTask<Stream>>? ConnectGuard =>
        AllowsLocalAddresses ? null : (endPoint, ct) => WebhookSender.ConnectGuardedAsync(endPoint, _Resolve, ct);
}
