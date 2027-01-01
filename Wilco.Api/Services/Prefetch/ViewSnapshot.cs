using System.Collections.Concurrent;

namespace Wilco.Api.Services.Prefetch;

/// <summary>
///     Snapshot of a heavy view of a report ("the report page should display instantly"): one value per
///     datacenter and per view (filters), served at once; older than the interval or marked to be read again, it is served as is and its
///     reread starts in the background. Only the first opening of a view (or the "Refresh" button) waits for the read. A single read at a time
///     per view; background reads carry neither the caller nor its cancellation. Bounded to the recently opened views (<see cref="Prune" />).
///     Counterpart of <see cref="AnalysisSnapshot{TSource, TValue}" /> (per-VM computation, synchronous) for an asynchronous read per datacenter.
/// </summary>
internal sealed class ViewSnapshot<TValue>(TimeProvider time, Func<TValue, bool>? failed = null) where TValue : class
{
    private readonly ConcurrentDictionary<(string DatacenterId, string View), Entry> _Entries = new();
    private readonly ConcurrentDictionary<(string DatacenterId, string View), Lazy<Task<TValue>>> _Reading = new();

    /// <summary>Forced readings in progress ("Refresh"): two at once share the same one.</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, string View), Lazy<Task<TValue>>> _Forcing = new();
    private readonly Dictionary<string, int> _Generations = new(StringComparer.Ordinal);
    private readonly Lock _GenerationLock = new();

    /// <summary>
    ///     Value of the view: kept, served at once (read again in the background if older than <paramref name="maxAge" />, failed or marked);
    ///     absent or <paramref name="force" />: read and awaited. <paramref name="read" /> never receives the caller's cancellation:
    ///     a page that is left lets the read finish and fill the snapshot.
    /// </summary>
    public async Task<TValue> GetAsync(string datacenterId, string view, Func<CancellationToken, Task<TValue>> read, TimeSpan maxAge, bool force, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var id = (datacenterId, view);
        var now = time.GetUtcNow();
        if (!force && _Entries.TryGetValue(id, out var entry))
        {
            entry.Used = now;
            if (entry.Stale || now - entry.ReadAt >= maxAge)
                _ = Background(id, entry.Read);
            return entry.Value;
        }

        // Forced: never the reading already in progress (it may date from before), but a single forced one at a time.
        var reading = Shared(id, () => ReadAsync(id, read, now), force ? _Forcing : _Reading);
        return await reading.WaitAsync(ct);
    }

    /// <summary>Up-to-date value of the view: joins the reread in progress (started by <see cref="GetAsync" />), otherwise reads it; never the kept value.</summary>
    public Task<TValue> LatestAsync(string datacenterId, string view, Func<CancellationToken, Task<TValue>> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var id = (datacenterId, view);
        return Shared(id, () => ReadAsync(id, read, time.GetUtcNow())).WaitAsync(ct);
    }

    /// <summary>
    ///     Forgets all views of a datacenter (data changed by an action): the next opening reads again and waits. A read already
    ///     in flight is no longer joined and does not store its result (it dates from before the action).
    /// </summary>
    public void Forget(string datacenterId)
    {
        lock (_GenerationLock)
        {
            _Generations[datacenterId] = _Generations.GetValueOrDefault(datacenterId) + 1;
            foreach (var id in _Entries.Keys)
                if (string.Equals(id.DatacenterId, datacenterId, StringComparison.Ordinal))
                    _Entries.TryRemove(id, out _);
            foreach (var id in _Reading.Keys)
                if (string.Equals(id.DatacenterId, datacenterId, StringComparison.Ordinal))
                    _Reading.TryRemove(id, out _);
            foreach (var id in _Forcing.Keys)
                if (string.Equals(id.DatacenterId, datacenterId, StringComparison.Ordinal))
                    _Forcing.TryRemove(id, out _);
        }
    }

    private int GenerationOf(string datacenterId)
    {
        lock (_GenerationLock)
            return _Generations.GetValueOrDefault(datacenterId);
    }

    /// <summary>Reads a kept view again in the background (guest or node absent from the snapshot); nothing if it is not kept.</summary>
    public void Refresh(string datacenterId, string view)
    {
        if (_Entries.TryGetValue((datacenterId, view), out var entry))
            _ = Background((datacenterId, view), entry.Read);
    }

    /// <summary>
    ///     Background reread (report scheduler): each view opened since <paramref name="usedSince" /> and older than
    ///     <paramref name="maxAge" /> is read again, one after the other; the others are forgotten (<see cref="Prune" />).
    /// </summary>
    public Task WarmAsync(DateTimeOffset usedSince, TimeSpan maxAge, CancellationToken ct) => WarmAsync(usedSince, _ => maxAge, ct);

    /// <summary>Like <see cref="WarmAsync(DateTimeOffset, TimeSpan, CancellationToken)" />, with an age specific to each view (time step of its history).</summary>
    public async Task WarmAsync(DateTimeOffset usedSince, Func<string, TimeSpan> maxAgeOf, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(maxAgeOf);
        Prune(usedSince);
        foreach (var (id, entry) in _Entries.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (!entry.Stale && time.GetUtcNow() - entry.ReadAt < maxAgeOf(id.View))
                continue;
            try
            {
                await Background(id, entry.Read);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // An unreadable view does not stop the reread of the others; it stays served, read again on the next pass.
            }
        }
    }

    /// <summary>Forgets the views not opened since <paramref name="usedSince" />: the snapshot only keeps the recently served filters.</summary>
    public void Prune(DateTimeOffset usedSince)
    {
        foreach (var (id, entry) in _Entries)
            if (entry.Used < usedSince)
                _Entries.TryRemove(new KeyValuePair<(string, string), Entry>(id, entry));
    }

    internal int Count => _Entries.Count;

    /// <summary>Read age of a kept view; null if absent.</summary>
    internal DateTimeOffset? ReadAt(string datacenterId, string view) => _Entries.TryGetValue((datacenterId, view), out var entry) ? entry.ReadAt : null;

    /// <summary>Reread without the caller (neither their permissions, nor their request, nor its cancellation): the execution context is not flowed.</summary>
    private Task<TValue> Background((string DatacenterId, string View) id, Func<CancellationToken, Task<TValue>> read)
    {
        using (ExecutionContext.SuppressFlow())
            return Shared(id, () => Task.Run(() => ReadAsync(id, read, time.GetUtcNow())));
    }

    /// <summary>A single read at a time per view: a second call joins the one in progress.</summary>
    private Task<TValue> Shared((string DatacenterId, string View) id, Func<Task<TValue>> start,
        ConcurrentDictionary<(string DatacenterId, string View), Lazy<Task<TValue>>>? among = null)
    {
        var readings = among ?? _Reading;
        var candidate = new Lazy<Task<TValue>>(start);
        var running = readings.GetOrAdd(id, candidate);
        if (ReferenceEquals(running, candidate))
            _ = candidate.Value.ContinueWith(t =>
            {
                _ = t.Exception;
                readings.TryRemove(new KeyValuePair<(string, string), Lazy<Task<TValue>>>(id, candidate));
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return running.Value;
    }

    private async Task<TValue> ReadAsync((string DatacenterId, string View) id, Func<CancellationToken, Task<TValue>> read, DateTimeOffset startedAt)
    {
        var generation = GenerationOf(id.DatacenterId);
        var value = await read(CancellationToken.None);
        lock (_GenerationLock)
        {
            // An action emptied the datacenter during the read: its value is the earlier one, it is not kept.
            if (_Generations.GetValueOrDefault(id.DatacenterId) != generation)
                return value;
            // A background reread does not count as an opening: a view no longer reopened ends up forgotten.
            var used = _Entries.TryGetValue(id, out var previous) ? previous.Used : startedAt;
            _Entries[id] = new Entry(value, startedAt, read) { Used = used, Stale = failed?.Invoke(value) == true };
        }

        return value;
    }

    private sealed class Entry(TValue value, DateTimeOffset readAt, Func<CancellationToken, Task<TValue>> read)
    {
        public TValue Value { get; } = value;
        public DateTimeOffset ReadAt { get; } = readAt;
        public Func<CancellationToken, Task<TValue>> Read { get; } = read;
        public DateTimeOffset Used { get; set; }
        public bool Stale { get; set; }
    }
}
