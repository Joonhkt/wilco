using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Reading of the non-Ceph storage of the watched nodes (through SSH on the node): only one reading at a time per node, started alongside
///     the Proxmox reading so as never to delay it, and shared by all sessions like the rest of the live data. Each reading takes the
///     last finished read (kept at most <c>maxAge</c>, so that a slightly slow read does not leave a gap); a failed read
///     or a node that cannot do it is not retried before <c>retry</c> (the log is not flooded). Specific to the loop of one
///     datacenter, never shared between threads.
/// </summary>
internal sealed class LiveStorageMemory
{
    private readonly Dictionary<string, Entry> _Entries = new(StringComparer.Ordinal);

    /// <summary>
    ///     Reads to attach to the reading of <paramref name="at" /> for these nodes. <paramref name="read" /> reads a node (null: it cannot,
    ///     for example script too old or key not tried); an exception counts as a failure. A node no longer requested is forgotten.
    /// </summary>
    public IReadOnlyDictionary<string, StorageIoReading> Collect(IReadOnlyCollection<string> nodes, DateTimeOffset at, Func<string, Task<StorageIoReading?>> read,
        TimeSpan maxAge, TimeSpan retry)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(read);
        foreach (var gone in _Entries.Keys.Where(n => !nodes.Contains(n)).ToList())
            _Entries.Remove(gone);

        var readings = new Dictionary<string, StorageIoReading>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (!_Entries.TryGetValue(node, out var entry))
                _Entries[node] = entry = new Entry();
            if (entry.Pending is { IsCompleted: true } done)
            {
                entry.Pending = null;
                if (done.IsCompletedSuccessfully && done.Result is { } fresh)
                    (entry.Latest, entry.LatestAt) = (fresh, at);
                else
                    entry.RetryAt = at + retry;
            }

            if (entry.Pending is null && at >= entry.RetryAt)
                entry.Pending = StartSafe(read, node);
            if (entry.Latest is { } latest && at - entry.LatestAt <= maxAge)
                readings[node] = latest;
        }

        return readings;
    }

    private static Task<StorageIoReading?> StartSafe(Func<string, Task<StorageIoReading?>> read, string node)
    {
        try
        {
            return read(node);
        }
        catch (Exception ex)
        {
            return Task.FromException<StorageIoReading?>(ex);
        }
    }

    private sealed class Entry
    {
        public Task<StorageIoReading?>? Pending { get; set; }
        public StorageIoReading? Latest { get; set; }
        public DateTimeOffset LatestAt { get; set; }
        public DateTimeOffset RetryAt { get; set; }
    }
}
