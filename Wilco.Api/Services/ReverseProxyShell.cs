using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using Renci.SshNet;
using Renci.SshNet.Common;
using Entities.Services;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Services;

/// <summary>Demo of the Reverse proxy page (Wilco:DemoReverseProxy section): acted fake HAProxy over SSH, proxies declared on first startup.</summary>
public sealed class ReverseProxyDemoOptions
{
    public const string SectionName = "Wilco:DemoReverseProxy";

    /// <summary>
    ///     Fake HAProxy over SSH: address of the fake service that acts out the read ("http://fake-services:8090/haproxy"); when set, the SSH read
    ///     of HAProxy goes through it, with no SSH connection or port test.
    /// </summary>
    public string? ShellUrl { get; set; }

    public List<DemoReverseProxyOptions> Proxies { get; set; } = [];
}

public sealed class DemoReverseProxyOptions
{
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Username { get; set; }
    public string? Note { get; set; }
}

/// <summary>SSH read of an HAProxy: host, read-only account, wilco's key, expected fingerprint (null: first read).</summary>
internal sealed record ReverseProxyShellTarget(string Name, string Address, int Port, string User, string PrivateKeyPem, string? ExpectedHostKey)
{
    public override string ToString() => $"{nameof(ReverseProxyShellTarget)} {{ Name = {Name}, Address = {Address}, Port = {Port}, User = {User} }}";
}

/// <summary>The server answers but refuses wilco's key for this account.</summary>
internal sealed class ReverseProxyAccessDeniedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Transport of the reading of an HAProxy: real SSH, or fake HAProxy in demo.</summary>
internal interface IReverseProxyShell
{
    /// <summary>
    ///     Reads the file (cat): exit code, output, host fingerprint. Host key different from the retained one:
    ///     <see cref="NodeShellHostKeyException" />; key refused: <see cref="ReverseProxyAccessDeniedException" />; unreachable:
    ///     <see cref="NodeShellUnreachableException" />.
    /// </summary>
    Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, CancellationToken ct);

    /// <summary>Ports that accept a TCP connection (unreadable proxy: what wilco sees anyway).</summary>
    Task<IReadOnlyList<int>> OpenPortsAsync(string host, IReadOnlyList<int> ports, TimeSpan timeout, CancellationToken ct);

    /// <summary>
    ///     Runs a command from the closed catalogue of the write (<see cref="ReverseProxyEditRules" />) with the write account:
    ///     exit code, output, errors, host fingerprint. Same exceptions as <see cref="ReadFileAsync" />.
    /// </summary>
    Task<ReverseProxyRun> RunAsync(ReverseProxyShellTarget target, ReverseProxyCommand command, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Outcome of a write command: exit code, output, errors, host fingerprint.</summary>
internal sealed record ReverseProxyRun(int Exit, string Output, string Error, string HostKey);

/// <summary>
///     Real SSH (SSH.NET): read-only account, wilco's key, host key compared with the retained one. On the server, the key is restricted to
///     "cat" of the file (command=…,restrict): the command sent is the same.
/// </summary>
/// <remarks>
///     Typed host resolved once and checked (<see cref="EndpointUrlRules.ResolveAllowedAsync" />, loopback, link-local and metadata
///     refused outside demo): SSH and port test go to the checked addresses only.
/// </remarks>
internal sealed class SshReverseProxyShell(EndpointUrlRules urls) : IReverseProxyShell
{
    /// <summary>Checked address to connect to over SSH; refused or not found: <see cref="NodeShellUnreachableException" />.</summary>
    private async Task<string> AddressAsync(string host, CancellationToken ct)
    {
        try
        {
            return await urls.ResolveAllowedAsync(host, ct) is [var first, ..] ? first.ToString() : throw new NodeShellUnreachableException(host);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException && !ct.IsCancellationRequested)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
    }

    public async Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, CancellationToken ct)
    {
        // Path revalidated and quoted before any connection: an import does not go through the validation of the save.
        var command = Entities.Validation.ReverseProxyValidator.ReadCommand(path) ?? throw new ArgumentException("Chemin du fichier HAProxy invalide", nameof(path));
        using var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(target.PrivateKeyPem)));
        var info = new Renci.SshNet.ConnectionInfo(await AddressAsync(target.Address, ct), target.Port, target.User, new PrivateKeyAuthenticationMethod(target.User, key)) { Timeout = timeout };
        var (connected, seen) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct, new PinnedSshOptions
        {
            AuthenticationRefused = ex => new ReverseProxyAccessDeniedException(ex.Message, ex),
            KeepErrorWhenCancelled = true
        });
        using var client = connected;

        try
        {
            using var run = client.CreateCommand(command);
            run.CommandTimeout = timeout;
            await run.ExecuteAsync(ct);
            client.Disconnect();
            return (run.ExitStatus ?? -1, run.ExitStatus == 0 ? run.Result : run.Error + run.Result, seen());
        }
        catch (SshAuthenticationException ex)
        {
            throw new ReverseProxyAccessDeniedException(ex.Message, ex);
        }
        catch (Exception ex) when (PinnedSsh.IsTransportError(ex) && !ct.IsCancellationRequested)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
    }

    public async Task<ReverseProxyRun> RunAsync(ReverseProxyShellTarget target, ReverseProxyCommand command, TimeSpan timeout, CancellationToken ct)
    {
        using var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(target.PrivateKeyPem)));
        var info = new Renci.SshNet.ConnectionInfo(await AddressAsync(target.Address, ct), target.Port, target.User, new PrivateKeyAuthenticationMethod(target.User, key)) { Timeout = timeout };
        var (connected, seen) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct, new PinnedSshOptions
        {
            AuthenticationRefused = ex => new ReverseProxyAccessDeniedException(ex.Message, ex),
            KeepErrorWhenCancelled = true
        });
        using var client = connected;
        try
        {
            using var run = client.CreateCommand(command.Text);
            run.CommandTimeout = timeout;
            await run.ExecuteAsync(ct);
            client.Disconnect();
            return new ReverseProxyRun(run.ExitStatus ?? -1, run.Result, run.Error, seen());
        }
        catch (SshAuthenticationException ex)
        {
            throw new ReverseProxyAccessDeniedException(ex.Message, ex);
        }
        catch (Exception ex) when (PinnedSsh.IsTransportError(ex) && !ct.IsCancellationRequested)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<int>> OpenPortsAsync(string host, IReadOnlyList<int> ports, TimeSpan timeout, CancellationToken ct)
    {
        // Address refused or not found: no port, whatever their state (no testing of the loopback through a name).
        IPAddress[] addresses;
        try
        {
            addresses = await urls.ResolveAllowedAsync(host, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException && !ct.IsCancellationRequested)
        {
            return [];
        }

        var open = await Task.WhenAll(ports.Select(async port =>
        {
            using var socket = new TcpClient();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            try
            {
                await socket.ConnectAsync(addresses, port, deadline.Token);
                return port;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                return 0;
            }
        }));
        return open.Where(p => p > 0).ToList();
    }
}

/// <summary>
///     Demo and tests: the read is acted out by the fake HAProxy of the fake services (GET {url}/ssh/connect then {url}/ssh), which answers the real
///     haproxy.cfg format, or refuses the key (403). No SSH connection; the web ports of a reachable host are 80 and 443.
/// </summary>
internal sealed class SimulatedReverseProxyShell(IHttpClientFactory http, IOptions<ReverseProxyDemoOptions> options) : IReverseProxyShell
{
    public Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, CancellationToken ct) =>
        ReadFileAsync(target, path, timeout, raw: false, ct);

    /// <summary>Read ("cat path"), or write command as is (<paramref name="raw" />), acted out by the fake proxy.</summary>
    private async Task<(int Exit, string Output, string HostKey)> ReadFileAsync(ReverseProxyShellTarget target, string path, TimeSpan timeout, bool raw, CancellationToken ct)
    {
        var baseUrl = options.Value.ShellUrl!.TrimEnd('/');
        var client = http.CreateClient(NetworkApplianceHttp.ClientName);
        client.Timeout = timeout;
        var who = $"host={Uri.EscapeDataString(target.Address)}&user={Uri.EscapeDataString(target.User)}";
        try
        {
            using var hello = await client.GetAsync($"{baseUrl}/ssh/connect?{who}", ct);
            if (hello.StatusCode == HttpStatusCode.Forbidden)
                throw new ReverseProxyAccessDeniedException(await hello.Content.ReadAsStringAsync(ct));
            if (!hello.IsSuccessStatusCode)
                throw new NodeShellUnreachableException(await hello.Content.ReadAsStringAsync(ct));
            var seen = (await hello.Content.ReadFromJsonAsync<FakeHello>(ct))?.HostKey ?? "";
            if (target.ExpectedHostKey is not null && seen != target.ExpectedHostKey)
                throw new NodeShellHostKeyException(seen);
            var answer = await client.GetFromJsonAsync<FakeAnswer>($"{baseUrl}/ssh?{who}&command={Uri.EscapeDataString(raw ? path : $"cat {path}")}", ct);
            return (answer?.Exit ?? -1, answer?.Output ?? "", seen);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }
    }

    public async Task<ReverseProxyRun> RunAsync(ReverseProxyShellTarget target, ReverseProxyCommand command, TimeSpan timeout, CancellationToken ct)
    {
        var (exit, output, hostKey) = await ReadFileAsync(target, command.Text, timeout, raw: true, ct);
        return exit == 0 ? new ReverseProxyRun(exit, output, "", hostKey) : new ReverseProxyRun(exit, "", output, hostKey);
    }

    public Task<IReadOnlyList<int>> OpenPortsAsync(string host, IReadOnlyList<int> ports, TimeSpan timeout, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<int>>(host.StartsWith("dead", StringComparison.Ordinal) ? [] : ports.Where(p => p is 80 or 443).ToList());

    private sealed record FakeHello(string HostKey);

    private sealed record FakeAnswer(int Exit, string Output);
}
