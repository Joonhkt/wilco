using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Wilco.Api.Services;

/// <summary>
///     Outcome of a try: answer and its time; <see cref="Unavailable" />: ICMP is impossible from this server (TCP fallback);
///     <see cref="Refused" />: TCP connection refused by the host (so it is running on the network, with no service on this port).
/// </summary>
internal sealed record ReachResult(bool Reached, TimeSpan? Time = null, bool Unavailable = false, bool Refused = false);

/// <summary>Network tries towards a node coming back (read-only: a ping, a TCP connection opened then closed, nothing sent).</summary>
internal interface INodeReachability
{
    /// <summary>ICMP ping of the address; <see cref="ReachResult.Unavailable" /> if ICMP is refused here (container rights).</summary>
    Task<ReachResult> PingAsync(string host, TimeSpan timeout, CancellationToken ct);

    /// <summary>TCP connection to the port, closed right away.</summary>
    Task<ReachResult> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct);

    /// <summary>
    ///     TCP connection to the port and reading of the first line ("SSH-2.0-…" banner), nothing sent; reached if the banner is SSH.
    /// </summary>
    Task<ReachResult> BannerAsync(string host, int port, TimeSpan timeout, CancellationToken ct) => ConnectAsync(host, port, timeout, ct);
}

internal sealed class NodeReachability(ILogger<NodeReachability> logger) : INodeReachability
{
    public async Task<ReachResult> PingAsync(string host, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, timeout, cancellationToken: ct);
            return reply.Status == IPStatus.Success ? new ReachResult(true, TimeSpan.FromMilliseconds(reply.RoundtripTime)) : new ReachResult(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && NodeReturnRules.IcmpUnavailable(ex))
        {
            logger.LogInformation("Ping de {Host} impossible depuis ce serveur ({Message}) : repli TCP", host, ex.Message);
            return new ReachResult(false, Unavailable: true);
        }
        catch (PingException ex)
        {
            logger.LogDebug("Ping de {Host} sans réponse ({Message})", host, ex.InnerException?.Message ?? ex.Message);
            return new ReachResult(false);
        }
    }

    public async Task<ReachResult> ConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, limit.Token);
            return new ReachResult(true, stopwatch.Elapsed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ReachResult(false);
        }
        catch (SocketException ex)
        {
            logger.LogDebug("Connexion à {Host}:{Port} refusée ({Message})", host, port, ex.Message);
            return new ReachResult(false, Refused: ex.SocketErrorCode == SocketError.ConnectionRefused);
        }
    }

    public async Task<ReachResult> BannerAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, limit.Token);
            var stream = client.GetStream();
            var buffer = new byte[NodeReturnRules.BannerMaxBytes];
            var read = 0;
            // First line only (RFC 4253: "SSH-2.0-…" terminated by CRLF), bounded; nothing is sent.
            while (read < buffer.Length && Array.IndexOf(buffer, (byte)'\n', 0, read) < 0)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read), limit.Token);
                if (n == 0)
                    break;
                read += n;
            }

            var banner = System.Text.Encoding.ASCII.GetString(buffer, 0, read);
            return NodeReturnRules.IsSshBanner(banner) ? new ReachResult(true, stopwatch.Elapsed) : new ReachResult(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ReachResult(false);
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            logger.LogDebug("Bannière SSH de {Host}:{Port} illisible ({Message})", host, port, ex.Message);
            return new ReachResult(false, Refused: ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused });
        }
    }
}
