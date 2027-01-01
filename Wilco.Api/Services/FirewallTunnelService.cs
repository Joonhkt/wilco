using Wilco.Connecteur.Ssh;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Renci.SshNet.Common;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     IPsec tunnels read on the firewalls: last reads, background re-read, on-demand read of an access. Reusable elsewhere (VPN
///     of a client) through <see cref="ReadAsync(FirewallTarget, CancellationToken)" /> with an access that is not that of a gateway.
/// </summary>
internal interface IFirewallTunnelReader
{
    /// <summary>Last read of each saved firewall (empty before the first).</summary>
    IReadOnlyList<FirewallReadingDto> Latest { get; }

    /// <summary>Re-reads all saved firewalls, a few at a time (Settings); deleted accesses are forgotten.</summary>
    Task RefreshAsync(CancellationToken ct);

    /// <summary>Re-reads a saved firewall right away and keeps its read; null if it does not exist.</summary>
    Task<FirewallReadingDto?> ReadNowAsync(string firewallId, CancellationToken ct);

    /// <summary>Reads the tunnels of a firewall (read-only); an error is returned in <see cref="FirewallReadingDto.Error" />, never thrown.</summary>
    Task<FirewallReadingDto> ReadAsync(FirewallTarget target, CancellationToken ct);

    /// <summary>Forgets the read of a deleted access.</summary>
    void Forget(string firewallId);

    /// <summary>Current connections of a firewall (read-only, <paramref name="max" /> at most); a failure is returned, never thrown.</summary>
    Task<FirewallConnectionsReading> ReadConnectionsAsync(FirewallTarget target, int max, CancellationToken ct);
}

/// <summary>Connections read on a firewall, or the reason of a failure (missing right: "to authorize").</summary>
internal sealed record FirewallConnectionsReading(IReadOnlyList<FirewallConnection> Connections, string? Problem = null, bool NeedsRight = false);

/// <summary>
///     Read of the firewall tunnels, read-only: pfSense REST API (pfSense-pkg-RESTAPI v2, "X-API-Key" key), Stormshield HTTPS API
///     (read-only account: MONITOR GETSPD, MONITOR GETSA), otherwise SSH with the wilco key (swanctl --list-sas and
///     --list-conns, fallback ipsec statusall, with sudo -n if the account is not root). Run in the background after each read of the Network report,
///     never on page opening. The SSH host key is retained at the first read, then required.
/// </summary>
internal sealed class FirewallTunnelService(
    INetworkAccessStore store,
    NetworkApplianceHttp http,
    IFirewallShell shell,
    NodeSshService ssh,
    ISettingsService settings,
    TimeProvider time,
    ILogger<FirewallTunnelService> logger) : IFirewallTunnelReader, IDisposable
{
    /// <summary>SSH account of a firewall saved without an account ("wilco", suggested by the window).</summary>
    internal const string DefaultUser = Entities.Constants.Product.Id;

    private const string StormshieldApp = "sslclient";

    private readonly SemaphoreSlim _Running = new(1, 1);
    private readonly Lock _Lock = new();
    private Dictionary<string, FirewallReadingDto> _Latest = new(StringComparer.Ordinal);

    public IReadOnlyList<FirewallReadingDto> Latest
    {
        get
        {
            lock (_Lock)
                return [.. _Latest.Values];
        }
    }

    private TimeSpan Timeout => TimeSpan.FromSeconds(Math.Max(5, settings.GetInteger(ReseauSettings.FirewallTimeoutSeconds)));

    public void Dispose() => _Running.Dispose();

    public async Task RefreshAsync(CancellationToken ct)
    {
        await _Running.WaitAsync(ct);
        try
        {
            var targets = await store.GetFirewallTargetsAsync(ct);
            using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(ReseauSettings.FirewallParallel)));
            var readings = await Task.WhenAll(targets.Select(async target =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    return await ReadAsync(target, ct);
                }
                finally
                {
                    gate.Release();
                }
            }));
            lock (_Lock)
                _Latest = readings.ToDictionary(r => r.FirewallId, StringComparer.Ordinal);
        }
        finally
        {
            _Running.Release();
        }
    }

    public async Task<FirewallReadingDto?> ReadNowAsync(string firewallId, CancellationToken ct)
    {
        var target = (await store.GetFirewallTargetsAsync(ct)).FirstOrDefault(t => t.Id == firewallId);
        if (target is null)
            return null;
        var reading = await ReadAsync(target, ct);
        lock (_Lock)
            _Latest = new Dictionary<string, FirewallReadingDto>(_Latest, StringComparer.Ordinal) { [firewallId] = reading };
        return reading;
    }

    /// <summary>Forgets the read of a deleted access.</summary>
    public void Forget(string firewallId)
    {
        lock (_Lock)
        {
            var copy = new Dictionary<string, FirewallReadingDto>(_Latest, StringComparer.Ordinal);
            copy.Remove(firewallId);
            _Latest = copy;
        }
    }

    public async Task<FirewallReadingDto> ReadAsync(FirewallTarget target, CancellationToken ct)
    {
        var reading = new FirewallReadingDto { FirewallId = target.Id, ReadAt = time.GetUtcNow() };
        try
        {
            var (method, tunnels) = target switch
            {
                { Mode: FirewallAccessMode.Api, Kind: FirewallKind.Stormshield } => (Messages.Network_Firewall_Method_Stormshield, await StormshieldAsync(target, ct)),
                { Mode: FirewallAccessMode.Api } => (Messages.Network_Firewall_Method_PfSense, await PfSenseAsync(target, ct)),
                _ => await SshAsync(target, ct)
            };
            return reading with { ReadAt = time.GetUtcNow(), Method = method, Tunnels = tunnels };
        }
        catch (Exception ex) when (ex is ApplianceException or StormshieldRefusedException)
        {
            logger.LogInformation("Tunnels du pare-feu {Firewall} non lus : {Message}", target.Name, ex.Message);
            return reading with { ReadAt = time.GetUtcNow(), Error = ex.Message };
        }
        catch (Exception ex) when (ex is OverflowException or FormatException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // Answer of this firewall that cannot be used (counter out of range…): its own error, the others are still read.
            logger.LogWarning(ex, "Tunnels du pare-feu {Firewall} : réponse inexploitable", target.Name);
            return reading with { ReadAt = time.GetUtcNow(), Error = ex.Message };
        }
    }

    // ============================================================================ pfSense

    private async Task<IReadOnlyList<TunnelReading>> PfSenseAsync(FirewallTarget target, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(target.Secret))
            throw new ApplianceException(Messages.Validation_Network_FirewallKey);
        var baseUrl = target.Address.TrimEnd('/');

        async Task<JsonElement> GetAsync(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
            request.Headers.TryAddWithoutValidation("X-API-Key", target.Secret);
            request.Headers.Accept.ParseAdd("application/json");
            var reply = await http.SendAsync(request, target.Name, target.SkipTlsVerification, Timeout, ct);
            if (!reply.IsSuccess)
                throw NetworkApplianceHttp.Failure(target.Name, reply);
            return Json(target.Name, reply.Body);
        }

        var phase1s = await GetAsync("/api/v2/vpn/ipsec/phase1s");
        var phase2s = await GetAsync("/api/v2/vpn/ipsec/phase2s");
        var sas = await GetAsync("/api/v2/status/ipsec/sas");
        return FirewallParsers.PfSense(phase1s, phase2s, sas);
    }

    // ============================================================================ Stormshield

    private Task<IReadOnlyList<TunnelReading>> StormshieldAsync(FirewallTarget target, CancellationToken ct) =>
        WithStormshieldAsync(target, async run =>
        {
            var spd = await run("MONITOR GETSPD");
            var sa = await run("MONITOR GETSA");
            return Xml(target.Name, () => FirewallParsers.Stormshield(spd, sa));
        }, ct);

    /// <summary>
    ///     Stormshield API session (read-only account): <paramref name="work" /> runs its commands there, the session is closed at the
    ///     end (QUIT), even on failure.
    /// </summary>
    private async Task<T> WithStormshieldAsync<T>(FirewallTarget target, Func<Func<string, Task<string>>, Task<T>> work, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(target.Secret) || string.IsNullOrEmpty(target.Username))
            throw new ApplianceException(Messages.Validation_Network_FirewallPassword);
        var baseUrl = target.Address.TrimEnd('/');
        var cookies = new List<string>();

        async Task<ApplianceReply> SendAsync(HttpMethod method, string path, Dictionary<string, string>? form)
        {
            using var request = new HttpRequestMessage(method, baseUrl + path);
            if (form is not null)
                request.Content = new FormUrlEncodedContent(form);
            if (cookies.Count > 0)
                request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies));
            var reply = await http.SendAsync(request, target.Name, target.SkipTlsVerification, Timeout, ct);
            cookies.AddRange(reply.Cookies.Where(c => !cookies.Contains(c, StringComparer.Ordinal)));
            if (!reply.IsSuccess)
                throw NetworkApplianceHttp.Failure(target.Name, reply);
            return reply;
        }

        // Like the official client (stormshield.sns.sslclient): credentials in base64, then "serverd" session.
        var auth = await SendAsync(HttpMethod.Post, "/auth/admin.html", new Dictionary<string, string>
        {
            ["uid"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(target.Username)),
            ["pswd"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(target.Secret)),
            ["app"] = StormshieldApp
        });
        if (!auth.Body.Contains("AUTH_SUCCESS", StringComparison.Ordinal))
            throw new ApplianceException(F(Messages.Network_Firewall_StormshieldRefused, target.Name,
                auth.Body.Contains("ERR_BRUTEFORCE", StringComparison.Ordinal) ? "ERR_BRUTEFORCE" : "AUTH_FAILED"));
        var login = await SendAsync(HttpMethod.Post, "/api/auth/login", new Dictionary<string, string> { ["app"] = StormshieldApp, ["id"] = "0" });
        var session = Xml(target.Name, () => System.Xml.Linq.XDocument.Parse(login.Body).Descendants("sessionid").FirstOrDefault()?.Value);
        if (string.IsNullOrEmpty(session))
            throw new ApplianceException(F(Messages.Network_Firewall_StormshieldRefused, target.Name, "sessionid"));

        async Task<string> CommandAsync(string command)
        {
            var reply = await SendAsync(HttpMethod.Get, $"/api/command?sessionid={Uri.EscapeDataString(session)}&cmd={Uri.EscapeDataString(command)}", null);
            var (ok, message) = Xml(target.Name, () => FirewallParsers.StormshieldStatus(reply.Body));
            if (!ok)
                throw new StormshieldRefusedException(F(Messages.Network_Firewall_StormshieldRefused, target.Name, message ?? command));
            return reply.Body;
        }

        try
        {
            return await work(CommandAsync);
        }
        finally
        {
            try
            {
                await CommandAsync("QUIT");
            }
            catch (Exception ex) when (ex is ApplianceException or StormshieldRefusedException or HttpRequestException)
            {
                logger.LogDebug("Stormshield {Firewall} : fin de session refusée ({Message})", target.Name, ex.Message);
            }
        }
    }

    /// <summary>Command refused by serverd (account right, unknown command).</summary>
    private sealed class StormshieldRefusedException(string message) : Exception(message);

    // ============================================================================ current connections (links between services)

    public async Task<FirewallConnectionsReading> ReadConnectionsAsync(FirewallTarget target, int max, CancellationToken ct)
    {
        try
        {
            return target switch
            {
                { Mode: FirewallAccessMode.Api, Kind: FirewallKind.Stormshield } => await WithStormshieldAsync(target, async run =>
                {
                    try
                    {
                        var body = await run(string.Create(CultureInfo.InvariantCulture, $"MONITOR CONNECTION state=data maxcount={max}"));
                        return new FirewallConnectionsReading(Xml(target.Name, () => GuestLinkRules.ParseStormshield(FirewallParsers.SectionLines(body))));
                    }
                    catch (StormshieldRefusedException ex)
                    {
                        return new FirewallConnectionsReading([], ex.Message, NeedsRight: true);
                    }
                }, ct),
                { Mode: FirewallAccessMode.Api } => await PfSenseStatesAsync(target, max, ct),
                _ => await ConntrackAsync(target, max, ct)
            };
        }
        catch (Exception ex) when (ex is ApplianceException or StormshieldRefusedException)
        {
            return new FirewallConnectionsReading([], ex.Message);
        }
    }

    private async Task<FirewallConnectionsReading> PfSenseStatesAsync(FirewallTarget target, int max, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(target.Secret))
            throw new ApplianceException(Messages.Validation_Network_FirewallKey);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            target.Address.TrimEnd('/') + string.Create(CultureInfo.InvariantCulture, $"/api/v2/firewall/states?limit={max}"));
        request.Headers.TryAddWithoutValidation("X-API-Key", target.Secret);
        request.Headers.Accept.ParseAdd("application/json");
        var reply = await http.SendAsync(request, target.Name, target.SkipTlsVerification, Timeout, ct);
        if (reply.Status is System.Net.HttpStatusCode.Forbidden)
            return new FirewallConnectionsReading([], Messages.Links_FirewallRight, NeedsRight: true);
        if (!reply.IsSuccess)
            throw NetworkApplianceHttp.Failure(target.Name, reply);
        return new FirewallConnectionsReading(GuestLinkRules.ParsePfSense(Json(target.Name, reply.Body)));
    }

    private async Task<FirewallConnectionsReading> ConntrackAsync(FirewallTarget target, int max, CancellationToken ct)
    {
        if (await ssh.PrivateKeyAsync(ct) is not { } key)
            return new FirewallConnectionsReading([], Messages.Links_FirewallNoKey);
        return await OverSshAsync(target, key, async (session, token) =>
        {
            foreach (var command in new[] { FirewallCommands.Conntrack, FirewallCommands.Sudo(FirewallCommands.Conntrack) })
            {
                var (exit, output) = await session.RunAsync(command, token);
                if (output.Contains("command not found", StringComparison.OrdinalIgnoreCase))
                    return new FirewallConnectionsReading([], Messages.Links_ConntrackMissing);
                if (!FirewallCommands.Refused(exit, output) && !output.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase))
                    return new FirewallConnectionsReading(GuestLinkRules.ParseConntrack(output, max));
            }

            return new FirewallConnectionsReading([], Messages.Links_FirewallRight, NeedsRight: true);
        }, ct);
    }

    // ============================================================================ SSH (strongSwan, pfSense without API)

    private async Task<(string Method, IReadOnlyList<TunnelReading> Tunnels)> SshAsync(FirewallTarget target, CancellationToken ct)
    {
        var key = await ssh.PrivateKeyAsync(ct) ?? throw new ApplianceException(Messages.Network_Firewall_NoKey);
        return await OverSshAsync<(string, IReadOnlyList<TunnelReading>)>(target, key, async (session, token) =>
        {
            async Task<string?> RunAsync(string command)
            {
                foreach (var candidate in new[] { command, FirewallCommands.Sudo(command) })
                {
                    var (exit, output) = await session.RunAsync(candidate, token);
                    if (!FirewallCommands.Refused(exit, output))
                        return output;
                }

                return null;
            }

            if (await RunAsync(FirewallCommands.SwanctlSas) is { } sas)
                return (Messages.Network_Firewall_Method_Swanctl, FirewallParsers.Swanctl(sas, await RunAsync(FirewallCommands.SwanctlConns)));
            if (await RunAsync(FirewallCommands.StatusAll) is { } status)
                return (Messages.Network_Firewall_Method_StatusAll, FirewallParsers.IpsecStatusAll(status));
            throw new ApplianceException(F(Messages.Network_Firewall_NoSwan, target.Name, target.Username ?? DefaultUser));
        }, ct);
    }

    /// <summary>
    ///     SSH session to a firewall (read-only account, application key), with the configured timeout: the host key is retained at the first
    ///     connection, and failures are told the same way everywhere (timeout, host key changed, connection unreachable or cut).
    /// </summary>
    private async Task<T> OverSshAsync<T>(FirewallTarget target, string key, Func<IFirewallSession, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        var shellTarget = new FirewallShellTarget(target.Name, target.Address, target.Port ?? 22, target.Username ?? DefaultUser, key, target.HostKey);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            await using var session = await shell.ConnectAsync(shellTarget, Timeout, limit.Token);
            if (target.HostKey is null && session.HostKey.Length > 0)
                await store.PinHostKeyAsync(target.Id, session.HostKey, ct);
            return await read(session, limit.Token);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ApplianceException(F(Messages.Network_Firewall_Timeout, target.Name, (int)Timeout.TotalSeconds), ex);
        }
        catch (NodeShellHostKeyException ex)
        {
            throw new ApplianceException(F(Messages.Network_Firewall_HostKeyChanged, target.Name, target.HostKey, ex.Seen), ex);
        }
        // Connection cut in the middle of a command (SSH.NET: SshConnectionException, IOException…): told as an unreachable connection.
        catch (Exception ex) when (ex is NodeShellUnreachableException or SshException or SocketException or IOException)
        {
            throw new ApplianceException(F(Messages.Network_Firewall_SshUnreachable, target.Name, target.Address, ex.Message), ex);
        }
    }

    // ============================================================================ aides

    private static JsonElement Json(string name, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException ex)
        {
            throw new ApplianceException(F(Messages.Network_Firewall_Invalid, name, "JSON"), ex);
        }
    }

    private static T Xml<T>(string name, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (XmlException ex)
        {
            throw new ApplianceException(F(Messages.Network_Firewall_Invalid, name, "XML"), ex);
        }
    }
}
