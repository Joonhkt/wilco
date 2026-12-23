using System.Collections.Concurrent;

namespace Wilco.Connecteur.Proxmox;

/// <summary>
///     Nodes to avoid as the entry door of a datacenter while they are in maintenance (they restart): read by
///     <see cref="EntryFailover" /> at each URL choice, so that the job's reads and writes go through another node first.
///     An entry whose maintenance is finished (<c>stillActive</c> false) disappears on its own.
/// </summary>
public sealed class EntryAvoidance
{
    private readonly ConcurrentDictionary<(string Datacenter, string Node), (IReadOnlyCollection<string> Ids, Func<bool> StillActive)> _Nodes = new();

    /// <summary>Records the node (its name and known addresses) to avoid as long as <paramref name="stillActive" /> is true.</summary>
    public void Set(string datacenterId, string node, IReadOnlyCollection<string> ids, Func<bool> stillActive) =>
        _Nodes[(datacenterId, node)] = (ids, stillActive);

    public void Remove(string datacenterId, string node) => _Nodes.TryRemove((datacenterId, node), out _);

    /// <summary>Identifiers (names, addresses) of the nodes to avoid on this datacenter.</summary>
    public IReadOnlyCollection<string> Current(string datacenterId)
    {
        var ids = new List<string>();
        foreach (var (key, value) in _Nodes.Where(p => p.Key.Datacenter == datacenterId).ToList())
        {
            if (!value.StillActive())
                _Nodes.TryRemove(key, out _);
            else
                ids.AddRange(value.Ids);
        }

        return ids;
    }
}
