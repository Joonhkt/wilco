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
///     Gatus through its REST API (named HTTP client "gatus"), without authentication: states of all the probes then their availability
///     over 30 days. Reads shared for <see cref="ConnectorsSettings.GatusCacheSeconds" />. Gatus unreachable: the error is
///     returned to the caller (ApiException), never blocking; <see cref="CheckHealthAsync" /> turns it into a health item.
/// </summary>
internal sealed class GatusClient(IIntegrationStore store, ConnectorHttp http, ISettingsService settings, TimeProvider time)
    : IGatusClient, IConnectorProbe
{
    private const string Name = "Gatus";

    private readonly AsyncTtlCache<IReadOnlyList<GatusEndpointDto>> _Cache = new(time);

    public IntegrationType Type => IntegrationType.Gatus;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) => (await store.GetAsync(Type, ct)).IsReady;

    public async Task<IReadOnlyList<GatusEndpointDto>> GetEndpointsAsync(CancellationToken ct)
    {
        var integration = ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(ConnectorsSettings.GatusCacheSeconds));
        if (ttl <= TimeSpan.Zero)
            return await ReadAsync(integration, ct);
        var key = integration.Url + "\n" + integration.Options.SkipTlsVerification;
        return await _Cache.GetOrAddAsync(key, ttl, token => ReadAsync(integration, token), ct);
    }

    public async Task<HealthFindingDto?> CheckHealthAsync(CancellationToken ct)
    {
        if (!await IsConfiguredAsync(ct))
            return null;
        try
        {
            await GetEndpointsAsync(ct);
            return null;
        }
        catch (ApiException ex)
        {
            return new HealthFindingDto
            {
                Severity = HealthSeverity.Warning, Check = HealthCheckIds.GatusDown, Category = "Gatus", Title = Messages.Health_Gatus_Down, Detail = ex.Message,
                Link = "/integrations"
            };
        }
    }

    public async Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var endpoints = await ReadAsync(integration, ct);
        return (new IntegrationTestResult { Success = true, Message = F(Messages.Connector_Test_Gatus, endpoints.Count, endpoints.Count(e => !e.Healthy)) },
            new ConnectorSnapshot { Monitors = [] });
    }

    // GET /health: "{"status":"UP"}", public.
    public Task<IntegrationTestResult> ReachAsync(IntegrationSettings integration, CancellationToken ct) =>
        http.ReachAsync(ConnectorHttp.GatusClient, Name, integration, "/health", body => ConnectorHttp.IsJsonObject(body, "status"), ct);

    /// <summary>Availability reads run together (one Gatus instance, not a farm).</summary>
    private const int UptimeParallelReads = 4;

    private async Task<IReadOnlyList<GatusEndpointDto>> ReadAsync(IntegrationSettings integration, CancellationToken ct)
    {
        var reply = await GetAsync(integration, "/api/v1/endpoints/statuses?page=1&pageSize=100", ct);
        var endpoints = ConnectorHttp.Parse(Name, reply, GatusJson.ReadStatuses);
        // Availability over 30 days: a few reads at a time, not one per probe one after the other; the order of the list is kept.
        using var gate = new SemaphoreSlim(UptimeParallelReads);
        var uptimes = await Task.WhenAll(endpoints.Select(async endpoint =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var up = await GetAsync(integration, $"/api/v1/endpoints/{Uri.EscapeDataString(endpoint.Key)}/uptimes/30d", ct);
                return GatusJson.ReadUptime(up.Body);
            }
            catch (ApiException)
            {
                // Unreadable availability: unknown, the rest is read.
                return null;
            }
            finally
            {
                gate.Release();
            }
        }));
        return [.. endpoints.Select((endpoint, i) => endpoint with { Uptime30d = uptimes[i] })];
    }

    private async Task<ConnectorReply> GetAsync(IntegrationSettings integration, string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ConnectorHttp.Endpoint(integration, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var reply = await http.SendAsync(ConnectorHttp.GatusClient, Name, integration, request, ct);
        return reply.IsSuccess ? reply : throw ConnectorHttp.Failure(Name, reply, null, null);
    }
}
