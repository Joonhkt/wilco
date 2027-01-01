using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Wilco.Connecteur.Ssh;

/// <summary>Pure rules of the retained host key ("SHA256:…" fingerprint kept at the first connection).</summary>
internal static class HostKeyRules
{
    /// <summary>Fingerprint in the retained format, from the SHA-256 fingerprint given by SSH.NET.</summary>
    public static string Fingerprint(string sha256) => "SHA256:" + sha256;

    /// <summary>Key accepted: no retained key (first connection), or exactly the retained one.</summary>
    public static bool Accepts(string? expected, string seen) => expected is null || string.Equals(expected, seen, StringComparison.Ordinal);

    /// <summary>Connection refused because of the key: a key is retained, another was seen.</summary>
    public static bool Refused(string? expected, string seen) => expected is not null && seen.Length > 0 && !string.Equals(seen, expected, StringComparison.Ordinal);
}

/// <summary>Intended differences between transports, kept as they are.</summary>
internal sealed record PinnedSshOptions
{
    /// <summary>Keepalive: a long silent command is not cut by a firewall or a NAT (shell of a node).</summary>
    public TimeSpan? KeepAlive { get; init; }

    /// <summary>Key or account refused: exception thrown instead of "unreachable" (reading of an HAProxy: access denied).</summary>
    public Func<SshAuthenticationException, Exception>? AuthenticationRefused { get; init; }

    /// <summary>Cancellation requested: the original error propagates as is, without being translated into "unreachable".</summary>
    public bool KeepErrorWhenCancelled { get; init; }

    /// <summary>No retained key: receives the one seen before the login, false refuses it; null: accepted.</summary>
    public Func<string, bool>? FirstKey { get; init; }
}

/// <summary>
///     SSH connection with retained host key, common to the transports (node, firewall, HAProxy, Docker): the key seen is compared with the retained
///     one, another key throws <see cref="NodeShellHostKeyException" />, a network or SSH error <see cref="NodeShellUnreachableException" />
///     (with the key already seen). On failure, the client is disposed; the private key stays with the caller.
/// </summary>
internal static class PinnedSsh
{
    public static async Task<(SshClient Client, Func<string> HostKey)> ConnectAsync(Renci.SshNet.ConnectionInfo info, string? expectedHostKey, CancellationToken ct,
        PinnedSshOptions? options = null)
    {
        options ??= new PinnedSshOptions();
        var client = new SshClient(info);
        if (options.KeepAlive is { } keepAlive)
            client.KeepAliveInterval = keepAlive;
        var seen = "";
        var refusedFirst = false;
        client.HostKeyReceived += (_, e) =>
        {
            seen = HostKeyRules.Fingerprint(e.FingerPrintSHA256);
            e.CanTrust = HostKeyRules.Accepts(expectedHostKey, seen);
            // Asked again at each key exchange of the connection: the same key stays accepted.
            if (expectedHostKey is null && options.FirstKey is { } firstKey)
                e.CanTrust = !(refusedFirst = !firstKey(seen));
        };

        try
        {
            try
            {
                await client.ConnectAsync(ct);
            }
            catch (SshConnectionException) when (refusedFirst || HostKeyRules.Refused(expectedHostKey, seen))
            {
                throw new NodeShellHostKeyException(seen);
            }
            catch (SshAuthenticationException ex) when (options.AuthenticationRefused is { } refused)
            {
                throw refused(ex);
            }
            catch (Exception ex) when (IsTransportError(ex) && !(options.KeepErrorWhenCancelled && ct.IsCancellationRequested))
            {
                // Key or password refused: the host key has already been seen, it is given ("set the key for me" requires it next).
                throw new NodeShellUnreachableException(ex.Message, ex) { HostKey = seen.Length > 0 ? seen : null };
            }
        }
        catch
        {
            client.Dispose();
            throw;
        }

        return (client, () => seen);
    }

    /// <summary>Connection or transport error (SSH, network, timeout).</summary>
    public static bool IsTransportError(Exception ex) => ex is SshException or SocketException or TimeoutException or IOException;
}
