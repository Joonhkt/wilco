using System.Collections.Concurrent;

namespace Entities.Services;

/// <summary>
///     Grouping of repeated refusals in the audit (wrong token, call without token, rate exceeded on /mcp): one audited refusal per key
///     (IP address and kind of refusal) and per window, the following ones only counted; the first refusal of the next window says how many
///     were grouped. A loop of requests thus writes only one audit line per minute. Pure core (time passed as parameter), tested.
/// </summary>
public sealed class RefusalAuditGate
{
    /// <summary>Beyond that, finished windows are forgotten when a new one is created (memory bounded against many addresses).</summary>
    private const int PurgeAbove = 1000;

    private readonly ConcurrentDictionary<string, Window> _Windows = new(StringComparer.Ordinal);

    /// <summary>
    ///     Refusal of <paramref name="key" /> at <paramref name="now" />: null, not to be audited (counted); otherwise to be audited, with the number of
    ///     refusals grouped since the previous audited one (0 for the first).
    /// </summary>
    public int? Admit(string key, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(key);
        // Window created outside the factory: GetOrAdd may call the factory twice for the same key, only the kept value counts.
        var fresh = new Window(now);
        var entry = _Windows.GetOrAdd(key, fresh);
        if (ReferenceEquals(entry, fresh))
        {
            Purge(now, window);
            return 0;
        }

        lock (entry.Lock)
        {
            if (now < entry.Start + window)
            {
                entry.Grouped++;
                return null;
            }

            var grouped = entry.Grouped;
            entry.Start = now;
            entry.Grouped = 0;
            return grouped;
        }
    }

    private void Purge(DateTimeOffset now, TimeSpan window)
    {
        if (_Windows.Count <= PurgeAbove)
            return;
        foreach (var (key, entry) in _Windows)
        {
            if (now >= entry.Start + window)
                _Windows.TryRemove(key, out _);
        }
    }

    private sealed class Window(DateTimeOffset start)
    {
        public Lock Lock { get; } = new();
        public DateTimeOffset Start { get; set; } = start;
        public int Grouped { get; set; }
    }
}
