using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Hubs;

/// <summary>
///     Scope of each real-time connection: the groups given at connection (<see cref="ProxmoxHub" />) and what is needed to
///     recompute the rights. Rights changed: each tracked connection immediately receives the groups of its new scope and leaves
///     those it has lost, without disconnecting (invisible to the person, enforced by the server).
/// </summary>
public sealed class HubPerimeters(IHubContext<ProxmoxHub, IProxmoxHubClient> hub, IServiceProvider services, ILogger<HubPerimeters> logger) : IDisposable
{
    private readonly ConcurrentDictionary<string, Entry> _Connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _Refresh = new(1, 1);

    /// <summary>Connection opened with these groups; <paramref name="inputs" />: what was used to compute its rights.</summary>
    public void Track(string connectionId, AccessInputs inputs, IReadOnlyList<string> groups) => _Connections[connectionId] = new Entry(inputs, groups);

    public void Forget(string connectionId) => _Connections.TryRemove(connectionId, out _);

    /// <summary>Rights changed: groups recomputed for each tracked connection; a failure is logged, never thrown.</summary>
    public async Task RefreshAsync()
    {
        await _Refresh.WaitAsync();
        try
        {
            // Resolved here: the rights computation notifies real time when they change (circular dependency otherwise).
            var resolver = services.GetRequiredService<IAccessResolver>();
            foreach (var (connectionId, entry) in _Connections)
            {
                // One try per connection: the failure of one does not stop the recomputation of the following ones (groups too broad would be kept otherwise).
                try
                {
                    // Limit of the key reapplied: a connection opened by a restricted key never receives the groups of its whole person.
                    var access = await resolver.ResolveAsync(entry.Inputs, CancellationToken.None);
                    var groups = ProxmoxHub.GroupsOf(access);
                    foreach (var lost in entry.Groups.Except(groups, StringComparer.Ordinal))
                        await hub.Groups.RemoveFromGroupAsync(connectionId, lost);
                    foreach (var gained in groups.Except(entry.Groups, StringComparer.Ordinal))
                        await hub.Groups.AddToGroupAsync(connectionId, gained);
                    // Closed in the meantime: not put back in the list.
                    _Connections.TryUpdate(connectionId, entry with { Groups = groups }, entry);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Groupes temps réel non recalculés après un changement de droits");
                }
            }
        }
        finally
        {
            _Refresh.Release();
        }
    }

    public void Dispose() => _Refresh.Dispose();

    private sealed record Entry(AccessInputs Inputs, IReadOnlyList<string> Groups);
}
