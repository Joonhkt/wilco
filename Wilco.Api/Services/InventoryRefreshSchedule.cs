using System.Collections.Concurrent;

namespace Wilco.Api.Services;

/// <summary>
///     Times of the second inventory readings, one per datacenter: a request pushes back the due time of a loop already waiting,
///     otherwise it starts one. Everything goes through a single lock: a request arriving while the loop removes its entry is not lost, nor
///     does it leave a due time without a loop to wait for it.
/// </summary>
internal sealed class InventoryRefreshSchedule
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _At = new(StringComparer.Ordinal);
    private readonly object _Gate = new();

    /// <summary>True: no loop was waiting, the caller starts one; false: the due time of a running loop is pushed back.</summary>
    public bool Schedule(string datacenterId, DateTimeOffset due)
    {
        lock (_Gate)
        {
            if (_At.TryAdd(datacenterId, due))
                return true;
            _At[datacenterId] = due;
            return false;
        }
    }

    /// <summary>
    ///     Remaining wait of the loop before the reading; null: the due time is reached (or the entry removed), the loop stops and the
    ///     reading starts. A later request then starts a new loop.
    /// </summary>
    public TimeSpan? Remaining(string datacenterId, DateTimeOffset now)
    {
        lock (_Gate)
        {
            if (!_At.TryGetValue(datacenterId, out var at))
                return null;
            if (at > now)
                return at - now;
            _At.TryRemove(datacenterId, out _);
            return null;
        }
    }

    /// <summary>Forgets the due time of a datacenter (failed reading): the next request starts a loop.</summary>
    public void Clear(string datacenterId)
    {
        lock (_Gate)
            _At.TryRemove(datacenterId, out _);
    }
}
