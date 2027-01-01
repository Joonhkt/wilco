using Entities.Models;
using Entities.Settings;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>
///     Fine-grained history of the charts from Prometheus. Each read returns the points, or <c>null</c> when Prometheus is not configured,
///     does not answer, refuses the query or does not have (enough) points: the caller then falls back to Proxmox's history, as before.
/// </summary>
public interface IPrometheusHistory
{
    Task<IReadOnlyList<RrdPoint>?> GuestAsync(string datacenterId, bool lxc, int vmId, string timeframe, CancellationToken ct);

    Task<IReadOnlyList<NodeRrdPointDto>?> NodeAsync(string datacenterId, string node, string timeframe, CancellationToken ct);
}

internal sealed class PrometheusHistory(IPrometheusClient prometheus, ISettingsService settings, TimeProvider time, ILogger<PrometheusHistory> logger) : IPrometheusHistory
{
    public async Task<IReadOnlyList<RrdPoint>?> GuestAsync(string datacenterId, bool lxc, int vmId, string timeframe, CancellationToken ct)
    {
        var measures = await ReadAsync(datacenterId, PrometheusRules.GuestId(lxc, vmId), timeframe, false, ct);
        if (measures is null)
            return null;
        var points = PrometheusRules.GuestPoints(measures);
        return PrometheusRules.Usable(points.Count) ? points : null;
    }

    public async Task<IReadOnlyList<NodeRrdPointDto>?> NodeAsync(string datacenterId, string node, string timeframe, CancellationToken ct)
    {
        var measures = await ReadAsync(datacenterId, PrometheusRules.NodeId(node), timeframe, true, ct);
        if (measures is null)
            return null;
        var points = PrometheusRules.NodePoints(measures);
        return PrometheusRules.Usable(points.Count) ? points : null;
    }

    private async Task<PromMeasures?> ReadAsync(string datacenterId, string id, string timeframe, bool node, CancellationToken ct)
    {
        if (!prometheus.Configured || PrometheusRules.Window(timeframe, time.GetUtcNow()) is not { } window)
            return null;
        if (PrometheusRules.Filter(settings.GetText(PrometheusSettings.LabelFilter), datacenterId) is not { } filter)
        {
            logger.LogWarning("Filtre d'étiquettes de Prometheus invalide : historique de Proxmox");
            return null;
        }

        try
        {
            var queries = PrometheusRules.Queries(id, filter, window.Step, node);
            var tasks = queries.ToDictionary(q => q.Key, q => prometheus.QueryRangeAsync(q.Value, window, ct));
            await Task.WhenAll(tasks.Values);
            // Two servers behind the same filter (two datacenters, same VM number): which one is ours cannot be told.
            if (tasks.Values.Any(t => t.Result.Count > 1))
            {
                logger.LogWarning("Prometheus : plusieurs séries pour {Id}, le filtre d'étiquettes ne sépare pas les datacenters ; historique de Proxmox", id);
                return null;
            }

            PromSeries? One(string name) => tasks.TryGetValue(name, out var task) && task.Result.Count > 0 ? task.Result[0] : null;
            return new PromMeasures(One("cpu"), One("memUsed"), One("memTotal"), One("netIn"), One("netOut"), One("diskRead"), One("diskWrite"), One("rootUsed"),
                One("rootTotal"));
        }
        catch (PrometheusException ex)
        {
            logger.LogInformation("Prometheus : {Message} ; historique de Proxmox", ex.Message);
            return null;
        }
    }
}
