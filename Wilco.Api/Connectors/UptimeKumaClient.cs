using System.Net;
using System.Net.Http.Headers;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Connectors;

/// <summary>
///     Uptime Kuma through its public status pages (named HTTP client "uptimekuma"): for each configured page, its groups and
///     monitors, then their latest heartbeats. No authentication (a published status page is public); a monitor present on
///     two pages is only counted once. Reads shared for <see cref="ConnectorsSettings.UptimeKumaCacheSeconds" />.
/// </summary>
internal sealed class UptimeKumaClient(IIntegrationStore store, ConnectorHttp http, ISettingsService settings, TimeProvider time)
    : IUptimeKumaClient, IConnectorProbe
{
    private const string Name = "Uptime Kuma";

    private readonly AsyncTtlCache<IReadOnlyList<UptimeMonitorDto>> _Cache = new(time);
    private readonly AsyncTtlCache<double?> _Badges = new(time);

    public IntegrationType Type => IntegrationType.UptimeKuma;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) => (await store.GetAsync(Type, ct)).IsReady;

    public async Task<IReadOnlyList<UptimeMonitorDto>> GetMonitorsAsync(CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(ConnectorsSettings.UptimeKumaCacheSeconds));
        if (ttl <= TimeSpan.Zero)
            return await ReadAsync(integration, ct);
        // Key: the address and the pages read (a change of settings never serves the old read).
        var key = integration.Url + "\n" + string.Join(',', integration.Options.StatusPages) + "\n" + integration.Options.SkipTlsVerification;
        return await _Cache.GetOrAddAsync(key, ttl, token => ReadAsync(integration, token), ct);
    }

    public async Task<IReadOnlyDictionary<int, double>> GetUptime30dAsync(IReadOnlyCollection<int> monitorIds, CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var ttl = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ClientChecksSettings.Uptime30dCacheMinutes)));
        var result = new Dictionary<int, double>();
        foreach (var id in monitorIds.Distinct())
        {
            var key = integration.Url + "/badge/" + id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                if (await _Badges.GetOrAddAsync(key, ttl, token => ReadBadgeAsync(integration, id, token), ct) is { } uptime)
                    result[id] = uptime;
            }
            catch (ApiException)
            {
                // Unreadable badge (monitor not public, Uptime Kuma unreachable): availability unknown, the rest is read.
            }
        }

        return result;
    }

    public async Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var monitors = await ReadAsync(integration, ct);
        return (new IntegrationTestResult
        {
            Success = true,
            Message = F(Messages.Connector_Test_UptimeKuma, monitors.Count, integration.Options.StatusPages.Count,
                monitors.Count(m => m.Status == UptimeStatus.Down), monitors.Count(m => m.Status == UptimeStatus.Maintenance))
        }, new ConnectorSnapshot { Monitors = monitors });
    }

    // GET /api/entry-page: home page of the dashboard, JSON with "type" (public, read by the Uptime Kuma interface).
    public Task<IntegrationTestResult> ReachAsync(IntegrationSettings integration, CancellationToken ct) =>
        http.ReachAsync(ConnectorHttp.UptimeKumaClient, Name, integration, "/api/entry-page", body => ConnectorHttp.IsJsonObject(body, "type"), ct);

    private async Task<IReadOnlyList<UptimeMonitorDto>> ReadAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var all = new List<UptimeMonitorDto>();
        var seen = new HashSet<int>();
        foreach (var slug in integration.Options.StatusPages)
        {
            var page = await GetAsync(integration, "/api/status-page/" + Uri.EscapeDataString(slug), slug, ct);
            var heartbeats = await GetAsync(integration, "/api/status-page/heartbeat/" + Uri.EscapeDataString(slug), slug, ct);
            var monitors = ConnectorHttp.Parse(Name, page, UptimeKumaJson.ReadStatusPage);
            var (beats, uptime) = ConnectorHttp.Parse(Name, heartbeats, UptimeKumaJson.ReadHeartbeats);
            all.AddRange(UptimeKumaJson.Combine(monitors, beats, uptime).Where(m => seen.Add(m.Id)));
        }

        return all;
    }

    // GET /api/badge/{id}/uptime/720: public SVG badge of the monitor (720 hours = 30 days).
    private async Task<double?> ReadBadgeAsync(IntegrationSettings integration, int id, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            ConnectorHttp.Endpoint(integration, $"/api/badge/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}/uptime/720"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/svg+xml"));
        var reply = await http.SendAsync(ConnectorHttp.UptimeKumaClient, Name, integration, request, ct);
        return reply.IsSuccess ? UptimeKumaJson.ReadBadgePercent(reply.Body) : throw ConnectorHttp.Failure(Name, reply, null, null, withBody: false);
    }

    private async Task<ConnectorReply> GetAsync(IntegrationSettings integration, string path, string slug, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ConnectorHttp.Endpoint(integration, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var reply = await http.SendAsync(ConnectorHttp.UptimeKumaClient, Name, integration, request, ct);
        // Unknown or unpublished page: 404, or an "ok: false" refusal depending on the version.
        if (reply.Status == HttpStatusCode.NotFound || (reply.IsSuccess && UptimeKumaJson.ReadFailure(reply.Body) is not null))
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_StatusPageNotFound, slug),
                UptimeKumaJson.ReadFailure(reply.Body));
        return reply.IsSuccess ? reply : throw ConnectorHttp.Failure(Name, reply, null, UptimeKumaJson.ReadFailure(reply.Body));
    }
}
