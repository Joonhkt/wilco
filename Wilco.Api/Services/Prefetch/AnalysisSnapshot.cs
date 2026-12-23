using System.Collections.Concurrent;

namespace Wilco.Api.Services.Prefetch;

/// <summary>
///     Snapshot of the heavy computations of a report (vulnerabilities and packages of each VM: Reports › Vulnerabilities, Installed,
///     Services), kept warm in the background so that the page displays at once. One value per VM and per language, tied to the read it comes
///     from (same object) and to a key (vulnerability databases, settings, day): read changed (VM read again, packages updated by wilco) or
///     absent, the value is recomputed at once for that VM only; key alone changed, the old one is served and the reading of its datacenter
///     starts again in the background. A single computation at a time per datacenter; bounded to the reads kept (<see cref="Prune" />).
///     Read-ahead of the next click: <see cref="PrefetchStore" />.
/// </summary>
internal sealed class AnalysisSnapshot<TSource, TValue> where TSource : class
{
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId, string Language), Entry> _Entries = new();
    private readonly ConcurrentDictionary<string, Lazy<Task>> _Warming = new(StringComparer.Ordinal);

    /// <summary>
    ///     Value of the VM: kept if its read and the key have not changed; read changed or absent: computed and kept; key alone changed:
    ///     the old one, <paramref name="stale" /> true (to be read again in the background).
    /// </summary>
    public TValue Get(string datacenterId, int vmId, string language, TSource source, string key, Func<TValue> compute, out bool stale)
    {
        ArgumentNullException.ThrowIfNull(compute);
        var id = (datacenterId, vmId, language);
        if (_Entries.TryGetValue(id, out var entry) && ReferenceEquals(entry.Source, source))
        {
            stale = entry.Key != key;
            return entry.Value;
        }

        stale = false;
        var value = compute();
        _Entries[id] = new Entry(source, key, value);
        return value;
    }

    /// <summary>Recomputes the value of the VM if its read or the key changed (background read); true if it was recomputed.</summary>
    public bool Refresh(string datacenterId, int vmId, string language, TSource source, string key, Func<TValue> compute)
    {
        ArgumentNullException.ThrowIfNull(compute);
        var id = (datacenterId, vmId, language);
        if (_Entries.TryGetValue(id, out var entry) && ReferenceEquals(entry.Source, source) && entry.Key == key)
            return false;
        _Entries[id] = new Entry(source, key, compute());
        return true;
    }

    /// <summary>Reading a datacenter again: only one at a time (a second call waits for the one in progress), never within the request that asks for it.</summary>
    public Task WarmAsync(string datacenterId, Action warm)
    {
        ArgumentNullException.ThrowIfNull(warm);
        var candidate = new Lazy<Task>(() => Task.Run(warm));
        var running = _Warming.GetOrAdd(datacenterId, candidate);
        if (ReferenceEquals(running, candidate))
            _ = candidate.Value.ContinueWith(_ => _Warming.TryRemove(new KeyValuePair<string, Lazy<Task>>(datacenterId, candidate)),
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return running.Value;
    }

    /// <summary>Forgets the VMs that no longer have a read (deleted, datacenter removed): the snapshot never exceeds the reads kept.</summary>
    public void Prune(Func<string, int, bool> keep)
    {
        ArgumentNullException.ThrowIfNull(keep);
        foreach (var id in _Entries.Keys.Where(k => !keep(k.DatacenterId, k.VmId)))
            _Entries.TryRemove(id, out _);
    }

    internal int Count => _Entries.Count;

    private sealed record Entry(TSource Source, string Key, TValue Value);
}
