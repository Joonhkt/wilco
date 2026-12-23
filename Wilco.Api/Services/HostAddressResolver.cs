using System.Net;
using System.Net.Sockets;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>DNS resolution of a host name by the application server ("the client's domain points to their VM" check).</summary>
public interface IHostAddressResolver
{
    /// <summary>
    ///     IPv4 then IPv6 addresses of the name; <see cref="SocketException" /> if the name does not resolve; cancellation cuts the wait even
    ///     when the DNS does not answer (the system resolver ignores it).
    /// </summary>
    Task<IReadOnlyList<string>> ResolveAsync(string host, CancellationToken ct);
}

internal sealed class HostAddressResolver : IHostAddressResolver
{
    public async Task<IReadOnlyList<string>> ResolveAsync(string host, CancellationToken ct) =>
    [
        .. (await Dns.GetHostAddressesAsync(host, ct).WaitAsync(ct)).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .Select(a => NetworkAddress.Plain(a).ToString()).Distinct(StringComparer.Ordinal)
    ];
}
