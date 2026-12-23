using System.Net.Sockets;
using System.Text;
using Entities.Services;
using Entities.Settings;
using Renci.SshNet;
using Renci.SshNet.Common;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Services;

/// <summary>
///     Where to run a Docker command: SSH address and port, account of the docker group, wilco Docker private key, expected host fingerprint
///     (null: first connection). <see cref="HostId" />: datacenter and VM ("dc/104"), which tells apart two VMs with the same address (simulation).
///     <see cref="ToString" /> never shows the key.
/// </summary>
internal sealed record DockerShellTarget(string Address, int Port, string User, string PrivateKeyPem, string? ExpectedHostKey, string? HostId = null)
{
    public override string ToString() => $"{User}@{Address}:{Port}";
}

/// <summary>Exit code and fingerprint of the host key seen.</summary>
internal sealed record DockerShellResult(int ExitCode, string HostKey);

/// <summary>Terminal opened in a container (SSH pseudo-terminal): bytes received, keystrokes sent, window size.</summary>
internal interface IDockerTerminal : IAsyncDisposable
{
    /// <summary>Host key seen at connection.</summary>
    string HostKey { get; }

    /// <summary>Reads the output; 0: terminal closed.</summary>
    Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct);

    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct);

    void Resize(int columns, int rows);
}

/// <summary>Transport of the Docker commands: real SSH, or in-memory simulation for the demo and the tests (Wilco:SimulatedDocker).</summary>
internal interface IDockerShell
{
    /// <summary>Runs the command (optional standard input), output handed over line by line; cancellation cuts the command (logs).</summary>
    Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines,
        CancellationToken ct);

    /// <summary>
    ///     Runs the command in a pseudo-terminal (terminal in a container), directly through the channel in command mode: never typed
    ///     into an interactive shell of the host; the terminal closes with it.
    /// </summary>
    Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct);

}

/// <summary>
///     Real SSH (SSH.NET): account of the docker group, wilco ed25519 key, host key compared with the retained one. A cut during a
///     command (SSH, network) becomes <see cref="NodeShellUnreachableException" />: the caller returns it as a clean failure (audited).
/// </summary>
internal sealed class SshDockerShell(ISettingsService settings) : IDockerShell
{
    public async Task<DockerShellResult> ExecuteAsync(DockerShellTarget target, DockerCommand command, string? input,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var (client, key, seen) = await ConnectAsync(target, ct);
        using (key)
        using (client)
        {
            try
            {
                return await RunAsync(client, command, input, onLines, seen, ct);
            }
            catch (Exception ex) when (ex is SshException or SocketException or IOException or ObjectDisposedException && !ct.IsCancellationRequested)
            {
                throw new NodeShellUnreachableException(ex.Message, ex);
            }
        }
    }

    private async Task<DockerShellResult> RunAsync(SshClient client, DockerCommand command, string? input, Func<IReadOnlyList<string>, Task> onLines,
        Func<string> seen, CancellationToken ct)
    {
        using var run = client.CreateCommand(command.Script);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var maxLine = DockerOutputLimit.Characters(settings.GetInteger(DockerSettings.OutputMegabytes));
        InvalidDataException? tooLarge = null;
        var gate = new SemaphoreSlim(1, 1);
        async Task PumpAsync(Stream stream)
        {
            try
            {
                // Read on its own thread, never on a pool thread (SSH.NET's Read waits for the data).
                await BoundedLines.ReadBlockingAsync(stream, maxLine, async line =>
                {
                    await gate.WaitAsync(stop.Token);
                    try
                    {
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
                // Output too large (endless line, or the caller's cap): the command is cut.
                tooLarge ??= ex;
                await stop.CancelAsync();
            }
        }

        var execution = run.ExecuteAsync(stop.Token);
        if (input is not null)
        {
            await using var stdin = run.CreateInputStream();
            await stdin.WriteAsync(Encoding.UTF8.GetBytes(input), stop.Token);
        }

        try
        {
            await Task.WhenAll(execution, PumpAsync(run.OutputStream), PumpAsync(run.ExtendedOutputStream));
        }
        catch (Exception) when (tooLarge is not null && !ct.IsCancellationRequested)
        {
            // Output too large: the command is cut with the connection (whatever the error of the interrupted command).
            client.Disconnect();
            throw tooLarge;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Logs closed by the browser: the command is cut with the connection.
            client.Disconnect();
            throw;
        }

        client.Disconnect();
        if (tooLarge is not null)
            throw tooLarge;
        return new DockerShellResult(run.ExitStatus ?? -1, seen());
    }

    public async Task<IDockerTerminal> OpenTerminalAsync(DockerShellTarget target, DockerCommand command, int columns, int rows, CancellationToken ct)
    {
        var (client, key, seen) = await ConnectAsync(target, ct);
        try
        {
            var exec = await SshPtyExec.StartAsync(client, command.Script, Math.Clamp(columns, 20, 500), Math.Clamp(rows, 5, 200), ct);
            return new SshTerminal(client, key, exec, seen());
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException)
        {
            client.Dispose();
            key.Dispose();
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
        catch
        {
            client.Dispose();
            key.Dispose();
            throw;
        }
    }

    private async Task<(SshClient Client, PrivateKeyFile Key, Func<string> Seen)> ConnectAsync(DockerShellTarget target, CancellationToken ct)
    {
        var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(target.PrivateKeyPem)));
        var info = new Renci.SshNet.ConnectionInfo(target.Address, target.Port, target.User, new PrivateKeyAuthenticationMethod(target.User, key))
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(DockerSettings.ConnectSeconds)))
        };
        try
        {
            var (client, seen) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct);
            return (client, key, seen);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Exec channel with pseudo-terminal: the connection closes with it; a cut becomes <see cref="IOException" />.</summary>
    private sealed class SshTerminal(SshClient client, PrivateKeyFile key, SshPtyExec exec, string hostKey) : IDockerTerminal
    {
        public string HostKey { get; } = hostKey;

        // 0 when the channel closes: exit in the container, failed docker exec, or Ctrl+C before bash starts.
        public Task<int> ReadAsync(Memory<byte> buffer, CancellationToken ct) => exec.ReadAsync(buffer, ct);

        public async Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct)
        {
            try
            {
                await exec.WriteAsync(data, ct);
            }
            catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        public void Resize(int columns, int rows)
        {
            try
            {
                exec.Resize(Math.Clamp(columns, 20, 500), Math.Clamp(rows, 5, 200));
            }
            catch (Exception ex) when (ex is SshException or ObjectDisposedException or InvalidOperationException)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await exec.DisposeAsync();
            try
            {
                if (client.IsConnected)
                    client.Disconnect();
            }
            catch (Exception ex) when (ex is SshException or SocketException or ObjectDisposedException)
            {
                // Connection already cut.
            }

            client.Dispose();
            key.Dispose();
        }
    }
}
