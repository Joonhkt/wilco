using Entities.Models;

namespace Wilco.Pages.Datacenters;

/// <summary>
///     Readings of the node plan blocks (disks, network, 24 h load, services) started at the same time as the page: each block takes
///     its own only once, if it is for its node and its re-reading; otherwise (other key, already taken), it reads by itself.
/// </summary>
public sealed class NodePrefetch(string datacenterId, string node)
{
    public const string Disks = "disks";
    public const string Network = "network";
    public const string LoadDay = "load-day";
    public const string Services = "services";

    private readonly Dictionary<string, (int Key, object Read)> _Reads = new(StringComparer.Ordinal);

    /// <summary>Reading started for the <paramref name="part" /> block, to take at the block's <paramref name="key" /> re-reading.</summary>
    public void Add<T>(string part, int key, Task<ApiResponse<T>> read) => _Reads[part] = (key, read);

    /// <summary>The reading started for this block, only once; null if it is not for this node and this re-reading.</summary>
    public Task<ApiResponse<T>>? Take<T>(string part, string forDatacenter, string forNode, int key) =>
        string.Equals(forDatacenter, datacenterId, StringComparison.Ordinal) && string.Equals(forNode, node, StringComparison.Ordinal)
                                                                             && _Reads.Remove(part, out var read) && read.Key == key
            ? read.Read as Task<ApiResponse<T>>
            : null;
}
