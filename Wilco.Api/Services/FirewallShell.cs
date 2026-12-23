using System.Text;
using Entities.Services;
using Microsoft.Extensions.Options;
using Renci.SshNet;
using Wilco.Connecteur.Ssh;

namespace Wilco.Api.Services;

/// <summary>Demo of the Network report (Wilco:DemoNetwork section): firewalls, UniFi controller and tunnels declared at the first startup.</summary>
public sealed class NetworkDemoOptions
{
    public const string SectionName = "Wilco:DemoNetwork";

    /// <summary>
    ///     Fake firewall over SSH (strongSwan): address of the fake service that plays the commands ("http://fake-services:8090/strongswan");
    ///     once set, the SSH read of firewalls goes through it, without an SSH connection.
    /// </summary>
    public string? FirewallShellUrl { get; set; }

    public List<DemoFirewallOptions> Firewalls { get; set; } = [];

    public string? UnifiUrl { get; set; }
    public string? UnifiKey { get; set; }
    public string UnifiSite { get; set; } = "default";

    /// <summary>Tunnels declared by hand at the first startup: "name ; end A ; networks A ; end B ; networks B".</summary>
    public List<string> Tunnels { get; set; } = [];

    /// <summary>Devices added at the first startup: "name ; IP ; role ; description" (named end of a tunnel, "Lille").</summary>
    public List<string> Devices { get; set; } = [];
}

public sealed class DemoFirewallOptions
{
    public string Name { get; set; } = "";
    public string GatewayIp { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Username { get; set; }
    public string? Secret { get; set; }
}

/// <summary>SSH connection to a firewall: host, read-only account, wilco key, expected fingerprint (null: first read).</summary>
internal sealed record FirewallShellTarget(string Name, string Address, int Port, string User, string PrivateKeyPem, string? ExpectedHostKey)
{
    public override string ToString() => $"{nameof(FirewallShellTarget)} {{ Name = {Name}, Address = {Address}, Port = {Port}, User = {User} }}";
}

/// <summary>SSH session open on a firewall: only the commands of <see cref="FirewallCommands" /> go through it.</summary>
internal interface IFirewallSession : IAsyncDisposable
{
    /// <summary>Fingerprint of the host key seen.</summary>
    string HostKey { get; }

    Task<(int Exit, string Output)> RunAsync(string command, CancellationToken ct);
}

/// <summary>SSH transport of the tunnel read: real SSH, or fake firewall in the demo.</summary>
internal interface IFirewallShell
{
    /// <summary>Opens the session; host key different from the retained one: <see cref="NodeShellHostKeyException" />, unreachable: <see
    /// cref="NodeShellUnreachableException" />.</summary>
    Task<IFirewallSession> ConnectAsync(FirewallShellTarget target, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Real SSH (SSH.NET): read-only account, wilco key, host key compared with the retained one.</summary>
internal sealed class SshFirewallShell : IFirewallShell
{
    public async Task<IFirewallSession> ConnectAsync(FirewallShellTarget target, TimeSpan timeout, CancellationToken ct)
    {
        var key = new PrivateKeyFile(new MemoryStream(Encoding.ASCII.GetBytes(target.PrivateKeyPem)));
        try
        {
            var info = new Renci.SshNet.ConnectionInfo(target.Address, target.Port, target.User, new PrivateKeyAuthenticationMethod(target.User, key)) { Timeout = timeout };
            var (client, seen) = await PinnedSsh.ConnectAsync(info, target.ExpectedHostKey, ct);
            return new Session(client, key, seen());
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    private static void Dispose(SshClient client, PrivateKeyFile key)
    {
        client.Dispose();
        key.Dispose();
    }

    private sealed class Session(SshClient client, PrivateKeyFile key, string hostKey) : IFirewallSession
    {
        public string HostKey { get; } = hostKey;

        public async Task<(int Exit, string Output)> RunAsync(string command, CancellationToken ct)
        {
            if (!FirewallCommands.IsAllowed(command))
                throw new InvalidOperationException($"Commande refusée sur un pare-feu : {command}");
            using var run = client.CreateCommand(command);
            await run.ExecuteAsync(ct);
            return (run.ExitStatus ?? -1, run.Result + run.Error);
        }

        public ValueTask DisposeAsync()
        {
            if (client.IsConnected)
                client.Disconnect();
            Dispose(client, key);
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
///     Demo and tests: the commands are played by the fake strongSwan firewall of the fake services (GET {url}/ssh/connect then {url}/ssh),
///     which answers with the real output of swanctl or ipsec. No SSH connection.
/// </summary>
internal sealed class SimulatedFirewallShell(IHttpClientFactory http, IOptions<NetworkDemoOptions> options) : IFirewallShell
{
    public async Task<IFirewallSession> ConnectAsync(FirewallShellTarget target, TimeSpan timeout, CancellationToken ct)
    {
        var baseUrl = options.Value.FirewallShellUrl!.TrimEnd('/');
        var client = http.CreateClient(NetworkApplianceHttp.ClientName);
        client.Timeout = timeout;
        FakeHello? hello;
        try
        {
            hello = await client.GetFromJsonAsync<FakeHello>(
                $"{baseUrl}/ssh/connect?host={Uri.EscapeDataString(target.Address)}&user={Uri.EscapeDataString(target.User)}", ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new NodeShellUnreachableException(ex.Message, ex);
        }

        var seen = hello?.HostKey ?? "";
        if (target.ExpectedHostKey is not null && seen != target.ExpectedHostKey)
            throw new NodeShellHostKeyException(seen);
        return new Session(client, baseUrl, target, seen);
    }

    private sealed class Session(HttpClient client, string baseUrl, FirewallShellTarget target, string hostKey) : IFirewallSession
    {
        public string HostKey { get; } = hostKey;

        public async Task<(int Exit, string Output)> RunAsync(string command, CancellationToken ct)
        {
            if (!FirewallCommands.IsAllowed(command))
                throw new InvalidOperationException($"Commande refusée sur un pare-feu : {command}");
            var answer = await client.GetFromJsonAsync<FakeAnswer>(
                $"{baseUrl}/ssh?host={Uri.EscapeDataString(target.Address)}&user={Uri.EscapeDataString(target.User)}&command={Uri.EscapeDataString(command)}", ct);
            return (answer?.Exit ?? -1, answer?.Output ?? "");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed record FakeHello(string HostKey);

    private sealed record FakeAnswer(int Exit, string Output);
}
