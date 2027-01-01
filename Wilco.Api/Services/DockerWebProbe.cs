using System.Collections.Concurrent;
using System.Net;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;

namespace Wilco.Api.Services;

/// <summary>
///     Web interface of the published ports of Docker containers: each published TCP port is tried over https then http (an HTTP response,
///     whatever it is, is enough), on any port number; the result is kept (setting "web interfaces re-read").
///     Read-only: a GET of the home page, without following redirects; a refused (self-signed) certificate already proves https, nothing
///     is then sent. Simulated Docker (demo): assumed from the container port (<see cref="DockerViewRules.SimulatedWeb" />).
/// </summary>
internal sealed class DockerWebProbe : IDisposable
{
    private readonly ISettingsService _Settings;
    private readonly TimeProvider _Time;
    private readonly bool _Simulated;
    private readonly HttpClient _Http;

    /// <summary>Result per (address, port): "http", "https" or null (no web), and its date.</summary>
    private readonly ConcurrentDictionary<(string Address, int Port), (string? Web, DateTimeOffset At)> _Seen = new();

    /// <summary>Progress of the trials shown in the task banner ("Web ports: 8/20").</summary>
    private readonly IReadProgress? _Reads;

    /// <summary>The server presented a certificate during the https trial.</summary>
    private static readonly HttpRequestOptionsKey<bool> CertificateSeen = new("docker-web-certificate");

    public DockerWebProbe(ISettingsService settings, TimeProvider time, IOptions<WilcoOptions> options, IReadProgress? reads = null)
    {
        _Settings = settings;
        _Time = time;
        _Simulated = options.Value.SimulatedDocker;
        _Reads = reads;
        _Http = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            // Certificate verified normally; if it was presented, the port speaks https (even refused: self-signed, other name).
            ServerCertificateCustomValidationCallback = (request, certificate, _, errors) =>
            {
                if (certificate is not null)
                    request.Options.Set(CertificateSeen, true);
                return errors == System.Net.Security.SslPolicyErrors.None;
            }
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>Ports of a host tried together: a range of a thousand ports does not open a thousand connections at once.</summary>
    private const int ParallelProbes = 32;

    /// <summary>
    ///     Containers with the web interface of their published ports; <paramref name="probe" /> false (read before an action): only what
    ///     is already known, without any trial.
    /// </summary>
    public async Task<IReadOnlyList<DockerContainerDto>> MarkAsync(string address, IReadOnlyList<DockerContainerDto> containers, bool probe, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
            return containers;
        if (_Simulated)
            return [.. containers.Select(c => c with { Ports = [.. c.Ports.Select(p => p with { Web = DockerViewRules.SimulatedWeb(p) })] })];

        var ports = containers.SelectMany(c => c.Ports).Where(p => p is { Protocol: "tcp", HostPort: not null }).Select(p => p.HostPort!.Value).Distinct().ToList();
        if (probe)
        {
            var keep = TimeSpan.FromMinutes(Math.Max(1, _Settings.GetInteger(DockerSettings.WebProbeMinutes)));
            var now = _Time.GetUtcNow();
            // Cleanup: ports no longer published on this host (ephemeral ports recreated), trials two delays old (forgotten hosts).
            foreach (var (key, seen) in _Seen)
                if ((key.Address == address && !ports.Contains(key.Port)) || now - seen.At > 2 * keep)
                    _Seen.TryRemove(key, out _);
            var stale = ports.Where(p => !_Seen.TryGetValue((address, p), out var seen) || now - seen.At > keep).ToList();
            _Reads?.Begin(Messages.Reads_WebPorts, "", stale.Count);
            await Parallel.ForEachAsync(stale, new ParallelOptions { MaxDegreeOfParallelism = ParallelProbes, CancellationToken = ct }, async (port, token) =>
            {
                try
                {
                    _Seen[(address, port)] = (await ProbeAsync(address, port, token), _Time.GetUtcNow());
                }
                finally
                {
                    _Reads?.Step(Messages.Reads_WebPorts);
                }
            });
        }

        return [.. containers.Select(c => c with
        {
            Ports = [.. c.Ports.Select(p => p is { Protocol: "tcp", HostPort: { } host } && _Seen.TryGetValue((address, host), out var seen) ? p with { Web = seen.Web } : p)]
        })];
    }

    /// <summary>
    ///     Web interface of a port (service of a container on the VM page): "http", "https" or null, tried at most once per
    ///     re-read duration; simulated Docker: assumed from the port.
    /// </summary>
    public async Task<string?> WebAsync(string address, int port, CancellationToken ct)
    {
        if (_Simulated)
            return DockerViewRules.SimulatedWeb(new DockerPortDto { HostPort = port, ContainerPort = port });
        var keep = TimeSpan.FromMinutes(Math.Max(1, _Settings.GetInteger(DockerSettings.WebProbeMinutes)));
        if (_Seen.TryGetValue((address, port), out var seen) && _Time.GetUtcNow() - seen.At <= keep)
            return seen.Web;
        var web = await ProbeAsync(address, port, ct);
        _Seen[(address, port)] = (web, _Time.GetUtcNow());
        return web;
    }

    /// <summary>https first (an https server often answers 400 to plain http), then http; null: no HTTP response.</summary>
    private async Task<string?> ProbeAsync(string address, int port, CancellationToken ct)
    {
        var host = NetworkAddress.UrlHost(address);
        foreach (var scheme in new[] { "https", "http" })
        {
            if (await AnswersAsync($"{scheme}://{host}:{port.ToString(System.Globalization.CultureInfo.InvariantCulture)}/", ct))
                return scheme;
        }

        return null;
    }

    private async Task<bool> AnswersAsync(string url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(DockerSettings.WebProbeSeconds))));
        using var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = HttpVersion.Version11 };
        try
        {
            using var response = await _Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return true;
        }
        catch (HttpRequestException) when (request.Options.TryGetValue(CertificateSeen, out var seen) && seen)
        {
            // Certificate presented then refused (self-signed, other name): the port speaks https.
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException && !ct.IsCancellationRequested)
        {
            // No HTTP response (other protocol, closed port, timeout): not a web interface.
            return false;
        }
    }

    public void Dispose() => _Http.Dispose();
}
