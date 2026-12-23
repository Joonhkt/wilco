using System.Collections.Concurrent;

namespace Wilco.Api.Services;

/// <summary>
///     Short cache of Proxmox readings: deduplicates simultaneous readings (dashboard + inventory + page
///     open together) without serving stale data. A failure is never cached. A caller that accepts it (<c>stale</c>,
///     display of a page) gets the last successful reading made in advance (<c>warm</c>: background reading, next click), at most this long after it expired, while a new reading runs in the
///     background; an invalidation forgets it along with the rest: after a change, every caller waits for the new reading.
/// </summary>
internal sealed class AsyncTtlCache<T>(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Entry> _Entries = new(StringComparer.Ordinal);

    /// <summary>One sweep every so often: entries expired for longer than the longest "stale" delay requested are forgotten.</summary>
    private const int SweepEvery = 64;

    private long _Calls;
    private long _MaxStaleTicks;

    /// <summary>Entries kept (tests).</summary>
    internal int Count => _Entries.Count;

    /// <remarks>
    ///     <c>wait</c>: the caller waits for the shared reading at most this long (<see cref="TimeoutException" />), it continues for the others
    ///     (otherwise a silent storage would freeze every page that reads backups); only its failure removes it.
    ///     <c>patience</c> (with <c>stale</c>): if an earlier successful reading remains, even one not made in advance, the caller waits for the new
    ///     reading at most this long then gets the earlier one, the new reading continuing (otherwise a slow reading would freeze the pages).
    /// </remarks>
    public async Task<T> GetOrAddAsync(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken ct, TimeSpan stale = default,
        bool warm = false, TimeSpan wait = default, TimeSpan patience = default)
    {
        var now = time.GetUtcNow();
        if (stale.Ticks > Interlocked.Read(ref _MaxStaleTicks))
            Interlocked.Exchange(ref _MaxStaleTicks, stale.Ticks);
        if (Interlocked.Increment(ref _Calls) % SweepEvery == 0)
            Sweep(now);
        // The shared reading does not follow the caller's token: a closed tab does not cancel the others' reading.
        var candidate = new Entry(new Lazy<Task<T>>(() => factory(CancellationToken.None)), now + ttl, null, warm);
        // Expired entry replaced: its last successful reading stays beside the new reading, for whoever accepts to see it meanwhile.
        var entry = _Entries.AddOrUpdate(key, candidate, (_, current) => current.IsFresh(now) ? current : candidate with { Previous = current.LastGood(), Warm = warm });

        if (stale > TimeSpan.Zero && entry.Previous is { Warm: true } previous && previous.Expires + stale > now
            && !(entry.Value.IsValueCreated && entry.Value.Value.IsCompletedSuccessfully))
        {
            ObserveInBackground(key, entry);
            return previous.Value;
        }

        var last = stale > TimeSpan.Zero && patience > TimeSpan.Zero && entry.Previous is { } p && p.Expires + stale > now ? p : null;
        var limit = last is not null ? patience : wait;
        Task<T>? read = null;
        try
        {
            read = entry.Value.Value;
            return limit > TimeSpan.Zero ? await read.WaitAsync(limit, time, ct) : await read.WaitAsync(ct);
        }
        catch (TimeoutException) when (read is { IsCompleted: false })
        {
            // The caller gives up, the shared reading continues (never restarted or cancelled for the others): its failure will remove it.
            ObserveInBackground(key, entry);
            if (last is not null)
                return last.Value;
            throw;
        }
        catch when (!ct.IsCancellationRequested)
        {
            _Entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            throw;
        }
    }

    /// <summary>
    ///     Keys never read again (browsed folders of a backup, diagnostics): without this cleanup, every finished reading stayed in memory
    ///     forever. An expired entry is never served again, except as an earlier reading within the "stale" delay: kept until then.
    /// </summary>
    private void Sweep(DateTimeOffset now)
    {
        var keep = TimeSpan.FromTicks(Interlocked.Read(ref _MaxStaleTicks));
        foreach (var (key, entry) in _Entries)
            if (entry.Expires + keep < now && (!entry.Value.IsValueCreated || entry.Value.Value.IsCompleted))
                _Entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
    }

    public void Invalidate(string key) => _Entries.TryRemove(key, out _);

    /// <summary>
    ///     Forgets expired and finished entries (readings in progress are kept): for a cache whose keys change (VM list, modification
    ///     date), otherwise every old key stayed in memory. Not for caches that serve an expired reading again (<c>stale</c>).
    /// </summary>
    public void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var (key, entry) in _Entries)
            if (!entry.IsFresh(now))
                _Entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
    }

    /// <summary>Forgets the entries whose key matches the filter (including readings in progress: the next one will read again).</summary>
    public void InvalidateWhere(Func<string, bool> match)
    {
        foreach (var key in _Entries.Keys.Where(match))
            _Entries.TryRemove(key, out _);
    }

    /// <summary>New reading started for a caller served in advance: a failure removes it (never served again nor kept as the last reading).</summary>
    private void ObserveInBackground(string key, Entry entry) =>
        _ = entry.Value.Value.ContinueWith(t =>
        {
            _ = t.Exception;
            _Entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>Successful reading; <c>Warm</c>: made in advance (background reading or next-click reading), the only one that can be served after expiry.</summary>
    private sealed record Good(T Value, DateTimeOffset Expires, bool Warm);

    private sealed record Entry(Lazy<Task<T>> Value, DateTimeOffset Expires, Good? Previous, bool Warm)
    {
        /// <summary>
        ///     Still valid, or reading in progress (to share rather than start a second one). A failed reading is never
        ///     served again, even if the caller that was supposed to forget it had left (closed tab).
        /// </summary>
        public bool IsFresh(DateTimeOffset now) => Value.IsValueCreated
            ? !Value.Value.IsCompleted || (Value.Value.IsCompletedSuccessfully && Expires > now)
            : Expires > now;

        /// <summary>Successful reading of this entry, otherwise the one it replaced (new reading in progress or failed: never the failure).</summary>
        public Good? LastGood() => Value.IsValueCreated && Value.Value.IsCompletedSuccessfully ? new Good(Value.Value.Result, Expires, Warm)
            : Value.IsValueCreated && Value.Value.IsFaulted ? null
            : Previous;
    }
}
