using System.Net;
using System.Net.Sockets;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Common rule for outgoing HTTP to an address typed by a user (webhooks, Teams): never loopback (127/8, ::1, "localhost"), an
///     unspecified address (0/8, ::), link-local (169.254/16, fe80::/10), multicast or broadcast, nor a cloud metadata service
///     (169.254.169.254, 100.100.100.200, 168.63.129.16, fd00:ec2::254, metadata.google.internal).
///     The private network (10/8, 172.16/12, 192.168/16, fc00::/7) stays allowed: an "internal http://" webhook (GitLab, Semaphore)
///     is an intended use. Checked on input (written IP address) and at each connection (resolved addresses, against DNS rebinding).
///     Loopback: allowed for the administrator's outgoing calls (datacenters, PBS, Loki, Prometheus, Grafana, OIDC, maps, webhooks)
///     only with the startup option <see cref="LoopbackOption" /> (test stack, core on the host next to its services); never for
///     personal webhooks, never link-local or metadata.
/// </summary>
public static class OutboundAddressRules
{
    /// <summary>Configuration key of the startup option (variable <c>Wilco__Sortant__BouclageAutorise</c>), never a setting of the interface.</summary>
    public const string LoopbackOption = "Wilco:Sortant:BouclageAutorise";

    private static volatile bool _LoopbackAllowed;

    /// <summary>Loopback allowed for the administrator's outgoing calls: set once at startup by <see cref="SetLoopbackAllowed" />.</summary>
    public static bool LoopbackAllowed => _LoopbackAllowed;

    /// <summary>Sets the startup option <see cref="LoopbackOption" /> (API startup only, and tests that set it back to false).</summary>
    public static void SetLoopbackAllowed(bool allowed) => _LoopbackAllowed = allowed;

    private static readonly IPAddress[] _Metadata =
        [IPAddress.Parse("100.100.100.200"), IPAddress.Parse("168.63.129.16"), IPAddress.Parse("fd00:ec2::254")];

    private static readonly string[] _MetadataNames = ["metadata", "metadata.google.internal", "metadata.goog", "instance-data"];

    /// <summary>Like <see cref="IsForbiddenHost(string?)" />, loopback ("localhost", 127/8, ::1) allowed if <paramref name="allowLoopback" />.</summary>
    public static bool IsForbiddenHost(string? host, bool allowLoopback)
    {
        if (!allowLoopback)
            return IsForbiddenHost(host);
        var name = host?.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (name is "localhost" || (name?.EndsWith(".localhost", StringComparison.Ordinal) ?? false))
            return false;
        return name is not null && IPAddress.TryParse(name, out var ip) ? IsForbidden(ip, true) : IsForbiddenHost(host);
    }

    /// <summary>Like <see cref="IsForbidden(IPAddress)" />, loopback (127/8, ::1) allowed if <paramref name="allowLoopback" />; the rest still refused.</summary>
    public static bool IsForbidden(IPAddress ip, bool allowLoopback)
    {
        ArgumentNullException.ThrowIfNull(ip);
        return !(allowLoopback && IPAddress.IsLoopback(NetworkAddress.Plain(ip))) && IsForbidden(ip);
    }

    /// <summary>Refused host of a typed address: forbidden IP address written as is, "localhost" or name of a metadata service.</summary>
    public static bool IsForbiddenHost(string? host)
    {
        var name = host?.Trim().Trim('[', ']').TrimEnd('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(name))
            return true;
        if (IPAddress.TryParse(name, out var ip))
            return IsForbidden(ip);
        return name == "localhost" || name.EndsWith(".localhost", StringComparison.Ordinal) || _MetadataNames.Contains(name);
    }

    /// <summary>
    ///     Host allowed despite the guard (Settings › Vulnerabilities, list separated by commas or spaces): the exact name, ignoring case
    ///     and trailing dot; an empty list allows nothing.
    /// </summary>
    public static bool IsAllowedInternal(string? host, string? allowList)
    {
        var name = host?.Trim().Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(allowList))
            return false;
        return allowList.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(a => string.Equals(a.TrimEnd('.'), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    ///     Personal webhook (My account, anyone signed in): https only, never a host refused to all outgoing calls; an internal IP address
    ///     written as is (private, CGNAT, link-local, loopback) only if it is in the list of allowed hosts; a DNS name passes here and
    ///     its addresses are checked again at sending time (<see cref="IsAllowedPersonalAddresses" />).
    /// </summary>
    public static bool IsAllowedPersonalWebhook(Uri uri, string? allowList)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || IsForbiddenHost(uri.Host))
            return false;
        var name = uri.Host.Trim('[', ']');
        return !IPAddress.TryParse(name, out var ip) || !IsInternal(ip) || IsAllowedInternal(name, allowList);
    }

    /// <summary>Resolved addresses of a personal webhook at sending time: none internal, except an exact host of the allowed list; no address: refused.</summary>
    public static bool IsAllowedPersonalAddresses(string host, IReadOnlyCollection<IPAddress> addresses, string? allowList)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Count == 0 || IsForbiddenHost(host) || addresses.Any(IsForbidden))
            return false;
        return IsAllowedInternal(host, allowList) || !addresses.Any(IsInternal);
    }

    /// <summary>Internal network address: private (10/8, 172.16/12, 192.168/16, fc00::/7, fec0::/10), CGNAT (100.64/10), link-local, loopback or refused.</summary>
    public static bool IsInternal(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        ip = NetworkAddress.Plain(ip);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && Nat64(ip) is { } embedded)
            ip = embedded;
        if (IsForbidden(ip))
            return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (b[0] & 0xfe) == 0xfc || ip.IsIPv6SiteLocal || ip.IsIPv6LinkLocal;
        return b[0] == 10 || (b[0] == 172 && (b[1] & 0xf0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xc0) == 64);
    }

    /// <summary>Refused IP address (resolved or written): loopback, unspecified, link-local, multicast, broadcast or metadata.</summary>
    public static bool IsForbidden(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);
        ip = NetworkAddress.Plain(ip);
        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && Nat64(ip) is { } embedded)
            ip = embedded;
        if (IPAddress.IsLoopback(ip) || _Metadata.Contains(ip))
            return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return ip.Equals(IPAddress.IPv6Any) || ip.IsIPv6LinkLocal || ip.IsIPv6Multicast;
        var b = ip.GetAddressBytes();
        return b[0] == 0 || b[0] == 127 || (b[0] == 169 && b[1] == 254) || b[0] >= 224;
    }

    /// <summary>IPv4 address carried by the well-known NAT64 prefix (64:ff9b::/96), otherwise null.</summary>
    private static IPAddress? Nat64(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b[0] != 0x00 || b[1] != 0x64 || b[2] != 0xff || b[3] != 0x9b || b.Skip(4).Take(8).Any(x => x != 0))
            return null;
        return new IPAddress(b[12..]);
    }

    /// <summary>
    ///     TCP connection to the resolved and checked addresses (resolver replaceable by tests); <paramref name="allowedInternal" />:
    ///     allowed host (Settings › Vulnerabilities) connected as resolved, like <see cref="ResolveFeedAsync" />.
    /// </summary>
    public static async ValueTask<Stream> ConnectGuardedAsync(DnsEndPoint endPoint, Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken ct, Func<string, bool>? allowedInternal = null, bool? allowLoopback = null)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        var addresses = allowedInternal is null
            ? await ResolveAllowedAsync(endPoint.Host, resolve, ct, allowLoopback)
            : await ResolveFeedAsync(endPoint.Host, resolve, allowedInternal, ct, allowLoopback);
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

    /// <summary>
    ///     Addresses of the host, all allowed; a single forbidden one (or none): <see cref="HttpRequestException" />.
    ///     <paramref name="allowLoopback" />: null = the startup option (<see cref="LoopbackAllowed" />).
    /// </summary>
    public static async Task<IPAddress[]> ResolveAllowedAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct,
        bool? allowLoopback = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        var loopback = allowLoopback ?? LoopbackAllowed;
        var bare = host.Trim('[', ']');
        var addresses = IPAddress.TryParse(bare, out var literal) ? [literal] : await resolve(bare, ct).WaitAsync(ct);
        if (addresses.Length == 0 || IsForbiddenHost(bare, loopback) || addresses.Any(a => IsForbidden(a, loopback)))
            throw new HttpRequestException(F(Messages.Error_Outbound_Forbidden, bare));
        return addresses;
    }

    /// <summary>Addresses of a vulnerability database: allowed host, as resolved; otherwise the outgoing guard (<see cref="ResolveAllowedAsync" />).</summary>
    public static async Task<IPAddress[]> ResolveFeedAsync(string host, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<string, bool> allowedInternal,
        CancellationToken ct, bool? allowLoopback = null)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        ArgumentNullException.ThrowIfNull(allowedInternal);
        var bare = host.Trim('[', ']');
        if (!allowedInternal(bare))
            return await ResolveAllowedAsync(host, resolve, ct, allowLoopback);
        var addresses = IPAddress.TryParse(bare, out var literal) ? [literal] : await resolve(bare, ct).WaitAsync(ct);
        return addresses.Length > 0 ? addresses : throw new HttpRequestException(F(Messages.Error_Outbound_Forbidden, bare));
    }
}
