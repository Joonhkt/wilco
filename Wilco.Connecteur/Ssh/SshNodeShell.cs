using System.Net.Sockets;
using System.Text;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Renci.SshNet;
using Renci.SshNet.Common;
using Wilco.Connecteur.Coffre;

namespace Wilco.Connecteur.Ssh;

/// <summary>
///     Where to run an SSH command: address, expected host fingerprint (null: first time), standard input if any. Never the private key:
///     the connector reads it from its vault.
/// </summary>
public sealed record SshNodeTarget(string Address, string? ExpectedHostKey, string? Input = null)
{
    /// <summary>
    ///     First connection without expected fingerprint: receives the one seen, keeps it and says whether it is accepted; null: accepted, the
    ///     caller keeps it from the result (<see cref="NodeShellResult.HostKey" />).
    /// </summary>
    public Func<string, bool>? PremiereCle { get; init; }

    /// <summary>Never the private key or the standard input (root password of "join"), even in a log.</summary>
    public override string ToString() => $"{nameof(SshNodeTarget)} {{ Address = {Address}, Input = {(Input is null ? "(aucune)" : "***")} }}";
}

/// <summary>
///     Exit code of the command, fingerprint of the host key seen, and the end of its error output (stderr, bounded to
///     <see cref="NodeSshRules.StderrMax" /> characters: the exact message of qm, of apt).
/// </summary>
public sealed record NodeShellResult(int ExitCode, string HostKey, string Stderr = "");

/// <summary>
///     Root terminal of a node opened with the maintenance key ("shell" of the script): output read as is,
///     input and size sent to the real pseudo-terminal of sshd. Nothing that goes through is written to a log.
/// </summary>
public interface INodePty : IAsyncDisposable
{
    /// <summary>Reads the output; 0: terminal closed (shell ended).</summary>
    Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct);

    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    void Resize(int columns, int rows);
}

/// <summary>SSH terminal: the channel, then the connection, closed together.</summary>
internal sealed class SshNodePty(SshClient client, SshPtyExec exec) : INodePty
{
    public Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct) => exec.ReadAsync(buffer, ct);

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => exec.WriteAsync(data, ct);

    public void Resize(int columns, int rows) => exec.Resize(columns, rows);

    public async ValueTask DisposeAsync()
    {
        await exec.DisposeAsync();
        try
        {
            client.Disconnect();
        }
        catch (Exception ex) when (PinnedSsh.IsTransportError(ex) || ex is ObjectDisposedException)
        {
            // Already cut.
        }

        client.Dispose();
    }
}

/// <summary>
///     Real SSH (SSH.NET): root on the node, application key, host key compared with the retained one. The command is run as
///     is (the node's restricted script chooses what to do); the arming veto and the audit are up to the caller.
/// </summary>
internal sealed class SshNodeShell(IConnecteurSettings settings, ICoffreSecrets? coffre)
{
    /// <summary>
    ///     Runs a command on the node with the maintenance key: <c>cleVm</c>, read again on the VM of the connector outside the stack
    ///     (<see cref="Zone.CibleSshZone" />), otherwise the vault one.
    /// </summary>
    /// <summary>
    ///     Opens "shell" in a pseudo-terminal: vault key, retained host fingerprint required (never a first connection through this
    ///     path), refused pseudo-terminal reported (<see cref="NodeShellUnreachableException.PtyRefused" />). Veto and audit up to the caller.
    /// </summary>
    public async Task<INodePty> OpenPtyAsync(SshNodeTarget target, int columns, int rows, CancellationToken ct)
    {
        if (target.ExpectedHostKey is null)
            throw new NodeShellUnreachableException("empreinte d'hôte non retenue");
        if (coffre?.Lire(CleSecret.DeLaCleSsh()) is not { Length: > 0 } pem)
            throw new NodeShellUnreachableException(Messages.NodeSsh_NoKey);
        using var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(pem)));
        var info = new Renci.SshNet.ConnectionInfo(target.Address, 22, NodeSshRules.User, new PrivateKeyAuthenticationMethod(NodeSshRules.User, key))
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.SshConnectSeconds)))
        };
        var keepAlive = settings.GetInteger(MaintenanceSettings.SshKeepAliveSeconds) is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        var (client, _) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct, new PinnedSshOptions { KeepAlive = keepAlive });
        try
        {
            var exec = await SshPtyExec.StartAsync(client, NodeSshRules.Wire(NodeSshCommand.Shell), Math.Clamp(columns, 20, 500), Math.Clamp(rows, 5, 200), ct);
            return new SshNodePty(client, exec);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task<NodeShellResult> ExecuteAsync(SshNodeTarget target, string command, Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct,
        string? cleVm = null)
    {
        // Maintenance key read by the connector (vault, or file of its VM outside the stack), never received from the core; absent: nothing is run.
        if ((cleVm ?? coffre?.Lire(CleSecret.DeLaCleSsh())) is not { Length: > 0 } pem)
            throw new NodeShellUnreachableException(Messages.NodeSsh_NoKey);
        using var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(pem)));
        var info = new Renci.SshNet.ConnectionInfo(target.Address, 22, NodeSshRules.User, new PrivateKeyAuthenticationMethod(NodeSshRules.User, key))
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.SshConnectSeconds)))
        };
        // Keepalive: a long silent update is not cut by a firewall or a NAT.
        var keepAlive = settings.GetInteger(MaintenanceSettings.SshKeepAliveSeconds) is > 0 and var seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        var (connected, seen) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct,
            new PinnedSshOptions { KeepAlive = keepAlive, FirstKey = target.PremiereCle });
        using var client = connected;

        using var run = client.CreateCommand(command);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Same line cap as Docker: an endless line (hostile or binary output) cuts the command instead of filling memory.
        var maxLine = DockerOutputLimit.Characters(settings.GetInteger(DockerSettings.OutputMegabytes));
        InvalidDataException? tooLarge = null;
        var gate = new SemaphoreSlim(1, 1);
        var errors = new Queue<string>();
        async Task PumpAsync(Stream stream, bool stderr = false)
        {
            try
            {
                // Read on its own thread, never on a pool thread (SSH.NET's Read waits for the data).
                await BoundedLines.ReadBlockingAsync(stream, maxLine, async line =>
                {
                    await gate.WaitAsync(stop.Token);
                    try
                    {
                        if (stderr)
                        {
                            errors.Enqueue(line);
                            if (errors.Count > NodeSshRules.StderrLines)
                                errors.Dequeue();
                        }

                        await onLines([line]);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, stop.Token);
            }
            catch (InvalidDataException ex)
            {
                tooLarge ??= ex;
                await stop.CancelAsync();
            }
        }

        try
        {
            var execution = run.ExecuteAsync(stop.Token);
            if (target.Input is { } input)
            {
                // New script ("self-update"): sent on standard input, then closed so that the script finishes reading it.
                await using var stdin = run.CreateInputStream();
                await stdin.WriteAsync(Encoding.UTF8.GetBytes(input), stop.Token);
            }

            await Task.WhenAll(execution, PumpAsync(run.OutputStream), PumpAsync(run.ExtendedOutputStream, stderr: true));
        }
        catch (Exception) when (tooLarge is not null && !ct.IsCancellationRequested)
        {
            // Output too large: the command is cut with the connection; its outcome is unknown.
            client.Disconnect();
            throw new NodeShellInterruptedException(tooLarge.Message, tooLarge);
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException)
        {
            // Connection cut during a command: the caller audits it as a failure and switches to manual action, instead of a raw error.
            throw new NodeShellInterruptedException(ex.Message, ex);
        }

        client.Disconnect();
        if (tooLarge is not null)
            throw new NodeShellInterruptedException(tooLarge.Message, tooLarge);
        return new NodeShellResult(run.ExitStatus ?? -1, seen(), NodeSshRules.Stderr(errors));
    }
}
