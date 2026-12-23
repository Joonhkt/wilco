using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Hops of the Network report: latest readings, and their re-read after each background reading of the report.</summary>
internal interface INetworkRouteReader
{
    /// <summary>Latest hops read (one per node), empty before the first reading.</summary>
    IReadOnlyList<NetworkRoutesDto> Latest { get; }

    /// <summary>When they were (null: never since startup, or hops disabled).</summary>
    DateTimeOffset? ReadAt { get; }

    /// <summary>Reads the hops of each node of the datacenters read, towards the targets derived from this reading.</summary>
    Task RefreshAsync(IReadOnlyList<NetworkDatacenterFacts> datacenters, IReadOnlyList<NetworkPbsFacts> servers, CancellationToken ct);
}

/// <summary>
///     Hops of the Network report through the maintenance SSH key: each online and joined node runs "route" (reading: no arming, no
///     audit) towards the gateways of the other datacenters and the PBS (<see cref="NetworkReport.RouteTargets" />), a few nodes at a time,
///     each bounded in time (Settings). Run in the background after each reading of the report (<see cref="NetworkScheduler" />), never when
///     the page is opened. A node not read (no key, not joined, offline, unreachable, script too old) is marked as such with its reason.
/// </summary>
internal sealed class NetworkRouteService(
    NodeSshService ssh,
    IDatacenterRepository datacenters,
    IAccessContext access,
    ISettingsService settings,
    TimeProvider time,
    ILogger<NetworkRouteService> logger) : INetworkRouteReader, IDisposable
{
    private readonly SemaphoreSlim _Running = new(1, 1);
    private volatile Snapshot _Latest = new([], null);

    public IReadOnlyList<NetworkRoutesDto> Latest => _Latest.Routes;

    public DateTimeOffset? ReadAt => _Latest.At;

    public void Dispose() => _Running.Dispose();

    public async Task RefreshAsync(IReadOnlyList<NetworkDatacenterFacts> facts, IReadOnlyList<NetworkPbsFacts> servers, CancellationToken ct)
    {
        if (!settings.GetBoolean(ReseauSettings.RoutesEnabled))
        {
            _Latest = new Snapshot([], null);
            return;
        }

        // One reading at a time: a second one waits for the end of the first, then reads again (targets and joined nodes may have changed in between).
        await _Running.WaitAsync(ct);
        try
        {
            using var unrestricted = access.Unrestricted();
            var targets = NetworkReport.RouteTargets(facts, servers);
            var hasKey = await ssh.IsReadyAsync(ct);
            using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(ReseauSettings.RouteParallelNodes)));
            var reads = new List<Task<NetworkRoutesDto>>();
            NetworkRoutesDto[] routes;
            try
            {
                foreach (var dc in facts.Where(d => d.Reachable && d.Nodes.Count > 0))
                {
                    var record = await datacenters.GetAsync(dc.Id, ct);
                    if (record is null)
                        continue;
                    var joined = hasKey ? await ssh.JoinedAsync(dc.Id, ct) : new Dictionary<string, int?>();
                    var list = targets.GetValueOrDefault(dc.Id) ?? [];
                    reads.AddRange(dc.Nodes.OrderBy(n => n.Name, StringComparer.Ordinal).Select(async node =>
                    {
                        var row = new NetworkRoutesDto { DatacenterId = dc.Id, Node = node.Name, ReadAt = time.GetUtcNow() };
                        if (!hasKey)
                            return row with { Error = Messages.NodeSsh_NoKey };
                        if (!node.Online)
                            return row with { Error = F(Messages.Network_Routes_Offline, node.Name) };
                        if (!joined.ContainsKey(node.Name))
                            return row with { Error = F(Messages.NodeSsh_NotJoined, node.Name) };
                        if (list.Count == 0)
                            return row with { Error = Messages.Network_Routes_NoTarget };
                        await gate.WaitAsync(ct);
                        try
                        {
                            return await ReadAsync(record, node.Name, list, row, ct);
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }));
                }

                routes = await Task.WhenAll(reads);
            }
            catch
            {
                // A datacenter unreadable in the middle of the loop: the readings already started finish before their semaphore is released
                // (otherwise they stayed orphaned, and the next reading started others on top).
                await Task.WhenAll(reads.Select(r => r.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default)));
                throw;
            }

            // Dated only if at least one node has really been read: without a key, or if all the readings failed, the report does not say
            // "Hops read on …".
            _Latest = new Snapshot(routes, routes.Any(r => r.Error is null) ? time.GetUtcNow() : null);
        }
        finally
        {
            _Running.Release();
        }
    }

    /// <summary>"route" on a node, bounded by the maximum duration: once cut, what has been read is kept.</summary>
    private async Task<NetworkRoutesDto> ReadAsync(DatacenterRecord record, string node, IReadOnlyList<NetworkRouteTarget> targets, NetworkRoutesDto row,
        CancellationToken ct)
    {
        var hops = (int)Math.Clamp(settings.GetInteger(ReseauSettings.RouteHops), 1, NodeSshRules.RouteMaxHops);
        var wait = (int)Math.Clamp(settings.GetInteger(ReseauSettings.RouteWaitSeconds), 1, NodeSshRules.RouteMaxWait);
        var count = (int)Math.Clamp(settings.GetInteger(ReseauSettings.RouteTargets), 1, NodeSshRules.RouteMaxTargets);
        var argument = NodeSshRules.RouteArgument(hops, wait, targets.Take(count).Select(t => t.Ip).ToList());
        if (argument is null)
        {
            logger.LogWarning("Rebonds : cibles refusées pour {Node} sur {Datacenter}", node, record.Name);
            return row with { Error = Messages.Network_Routes_NoTarget };
        }

        var lines = new List<string>();
        Task Keep(IReadOnlyList<string> received)
        {
            lock (lines)
                lines.AddRange(received);
            return Task.CompletedTask;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, settings.GetInteger(ReseauSettings.RouteTimeoutSeconds))));
        var truncated = false;
        try
        {
            var run = await ssh.RunAsync(record, node, NodeSshCommand.Route, AppUser.System, Keep, limit.Token, argument);
            if (!run.Success)
                return row with { Error = run.Error ?? Messages.Network_Routes_Unreadable };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation("Rebonds : {Node} sur {Datacenter} coupés à la durée maximale", node, record.Name);
            truncated = true;
        }
        catch (ApiException ex)
        {
            return row with { Error = ex.Message };
        }

        string output;
        lock (lines)
            output = string.Join('\n', lines);
        return NetworkRoutes.Parse(output) is { } reading
            ? row with
            {
                ReadAt = time.GetUtcNow(), Tool = reading.Tool, DefaultGateway = reading.DefaultGateway, DefaultDevice = reading.DefaultDevice,
                Traces = reading.Traces, Truncated = truncated
            }
            : row with { Error = Messages.Network_Routes_Unreadable };
    }

    private sealed record Snapshot(IReadOnlyList<NetworkRoutesDto> Routes, DateTimeOffset? At);
}
