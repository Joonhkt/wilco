using System.Collections.Concurrent;

namespace Wilco.Api.Services;

/// <summary>
///     Last reading of each key, re-read in the background (Network report): a page always serves the last reading, even old, without
///     waiting; it only waits for a key never read. Two simultaneous re-reads of the same key make only one. A failed reading
///     does not erase the previous one.
/// </summary>
internal sealed class LatestReadCache<T>
{
    private readonly ConcurrentDictionary<string, T> _Values = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<T>>> _Running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<T>>> _Queued = new(StringComparer.Ordinal);

    /// <summary>The last kept reading, without ever reading (default if the key has not been read yet).</summary>
    public T? Latest(string key) => _Values.GetValueOrDefault(key);

    /// <summary>Keeps a value without reading (failed reading kept to be served, the next one replaces it).</summary>
    public void Remember(string key, T value) => _Values[key] = value;

    /// <summary>The last reading, otherwise a reading (awaited).</summary>
    public Task<T> GetAsync(string key, Func<CancellationToken, Task<T>> read, CancellationToken ct) =>
        _Values.TryGetValue(key, out var value) ? Task.FromResult(value) : RefreshAsync(key, read, ct);

    /// <summary>Re-reads the key (or joins the re-read in progress) and keeps the result.</summary>
    public Task<T> RefreshAsync(string key, Func<CancellationToken, Task<T>> read, CancellationToken ct)
    {
        // The shared reading does not follow the caller's token: a closed tab cancels neither that of others nor the background one.
        var running = _Running.GetOrAdd(key, k => new Lazy<Task<T>>(() => RunAsync(k, read)));
        return running.Value.WaitAsync(ct);
    }

    /// <summary>
    ///     Re-read after a write (SDN modified): a re-read in progress may have started before the write, it is awaited then followed
    ///     by a single other one; requests made during the wait join it. Never two simultaneous re-reads of a key.
    /// </summary>
    public Task<T> RefreshAfterRunningAsync(string key, Func<CancellationToken, Task<T>> read) =>
        _Queued.GetOrAdd(key, k => new Lazy<Task<T>>(() => QueueAsync(k, read))).Value;

    /// <summary>Forgets the keys absent from <paramref name="keys" /> (deleted datacenter or PBS).</summary>
    public void Keep(IReadOnlyCollection<string> keys)
    {
        foreach (var key in _Values.Keys.Where(k => !keys.Contains(k)))
            _Values.TryRemove(key, out _);
    }

    private async Task<T> QueueAsync(string key, Func<CancellationToken, Task<T>> read)
    {
        try
        {
            // Its failure does not count: the following re-read reads everything again.
            if (_Running.TryGetValue(key, out var running))
                await Task.WhenAny(running.Value);
        }
        finally
        {
            // Removed before re-reading: a write made during this re-read asks for another one.
            _Queued.TryRemove(key, out _);
        }

        return await RefreshAsync(key, read, CancellationToken.None);
    }

    private async Task<T> RunAsync(string key, Func<CancellationToken, Task<T>> read)
    {
        try
        {
            var value = await read(CancellationToken.None);
            _Values[key] = value;
            return value;
        }
        finally
        {
            _Running.TryRemove(key, out _);
        }
    }
}
