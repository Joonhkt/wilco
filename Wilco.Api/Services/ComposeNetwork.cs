using System.Net;
using System.Net.Sockets;

namespace Wilco.Api.Services;

/// <summary>
///     Network of the compose.yaml read at an address ("URL" of the New stack): name resolution and connection. The real network; a simulated
///     network
///     in the integration tests (private or public names led to a local server), the address check remaining that of the API.
/// </summary>
public interface IComposeNetwork
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);

    Task<Stream> ConnectAsync(IPAddress[] addresses, int port, CancellationToken ct);
}

/// <summary>The real network: system DNS, TCP connection to the first address that answers.</summary>
internal sealed class ComposeNetwork : IComposeNetwork
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) =>
        IPAddress.TryParse(host, out var ip) ? Task.FromResult<IPAddress[]>([ip]) : Dns.GetHostAddressesAsync(host, ct);

    public async Task<Stream> ConnectAsync(IPAddress[] addresses, int port, CancellationToken ct)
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
}

/// <summary>Address refused for the compose.yaml (loopback, link-local, unlisted private network): the message says why, and which setting to
/// open.</summary>
internal sealed class ComposeAddressRefusedException(string message) : IOException(message);
