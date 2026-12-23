using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>Probes read from the chosen source: <see cref="Monitors" /> null if no source is set or if the read failed (<see cref="Error" />).</summary>
internal sealed record ProbeRead(ProbeSource Source, IReadOnlyList<UptimeMonitorDto>? Monitors, string? Error = null)
{
    public bool Configured => Source != ProbeSource.None;
}

/// <summary>A single read of the probe states for the Client Home tile, the client page and the checks (rule <see cref="ProbeSourceRules" />).</summary>
internal interface IProbeSourceService
{
    Task<ProbeRead> ReadAsync(CancellationToken ct);

    /// <summary>Probes of the client in the read: Gatus group of its code, or Uptime Kuma rules (group name, prefix, tag).</summary>
    IReadOnlyList<UptimeMonitorDto> OfClient(ProbeRead read, ClientDto client, IReadOnlyCollection<string>? codes);

    /// <summary>30-day availability (0..1) of the requested probes.</summary>
    Task<IReadOnlyDictionary<int, double>> GetUptime30dAsync(ProbeRead read, IReadOnlyCollection<int> monitorIds, CancellationToken ct);
}

internal sealed class ProbeSourceService(IGatusClient gatus, IUptimeKumaClient uptime, ISettingsService settings) : IProbeSourceService
{
    public async Task<ProbeRead> ReadAsync(CancellationToken ct)
    {
        var source = ProbeSourceRules.Choose(settings.GetText(ConnectorsSettings.ProbeSourceChoice), await gatus.IsConfiguredAsync(ct), await uptime.IsConfiguredAsync(ct));
        try
        {
            return source switch
            {
                ProbeSource.Gatus => new ProbeRead(source, ProbeSourceRules.FromGatus(await gatus.GetEndpointsAsync(ct))),
                ProbeSource.UptimeKuma => new ProbeRead(source, await uptime.GetMonitorsAsync(ct)),
                _ => new ProbeRead(source, null)
            };
        }
        catch (ApiException ex)
        {
            return new ProbeRead(source, null, ex.Message);
        }
    }

    public IReadOnlyList<UptimeMonitorDto> OfClient(ProbeRead read, ClientDto client, IReadOnlyCollection<string>? codes) =>
        read.Monitors is null ? []
        : read.Source == ProbeSource.Gatus ? ProbeSourceRules.OfClient(read.Monitors, client.Code)
        : ClientRules.Monitors(read.Monitors, client, settings.GetText(ClientChecksSettings.MonitorTag), codes);

    public async Task<IReadOnlyDictionary<int, double>> GetUptime30dAsync(ProbeRead read, IReadOnlyCollection<int> monitorIds, CancellationToken ct)
    {
        if (read.Source == ProbeSource.UptimeKuma)
            return await uptime.GetUptime30dAsync(monitorIds, ct);
        return read.Monitors is null ? new Dictionary<int, double>() : read.Monitors.Where(m => monitorIds.Contains(m.Id) && m.Uptime30d is not null).ToDictionary(m => m.Id, m => m.Uptime30d!.Value);
    }
}
