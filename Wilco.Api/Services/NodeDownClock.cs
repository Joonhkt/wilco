using System.Collections.Concurrent;
using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>
///     Since when each node has been seen offline, according to the inventory readings (read again in the background): the "for 14 min" note of
///     the
///     "Remove from cluster…" window. In memory only: after an API restart, the duration starts again from the first reading.
/// </summary>
internal sealed class NodeDownClock(TimeProvider time)
{
    private readonly ConcurrentDictionary<(string Datacenter, string Node), DateTimeOffset> _Since = new();

    /// <summary>Nodes read: an offline node keeps its first date, an online node forgets it.</summary>
    public void Observe(string datacenterId, IEnumerable<NodeSummary> nodes)
    {
        var now = time.GetUtcNow();
        foreach (var node in nodes)
        {
            if (node.Online)
                _Since.TryRemove((datacenterId, node.Name), out _);
            else
                _Since.TryAdd((datacenterId, node.Name), now);
        }
    }

    /// <summary>First reading where the node was offline (and ever since), null if it has not been seen offline.</summary>
    public DateTimeOffset? Since(string datacenterId, string node) => _Since.TryGetValue((datacenterId, node), out var since) ? since : null;
}
