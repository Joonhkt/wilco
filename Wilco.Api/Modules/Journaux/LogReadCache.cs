using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Modules.Journaux;

/// <summary>
///     Logs: last raw read of each VM and container, per person (a command run in a VM is audited in their name). A
///     filter (level, search, bar) reuses it without running a command again; "Refresh" and "Retry" replace it. A VM without an agent
///     keeps its error there, so as not to be run again on each filter. A cut off or failed read never goes in.
/// </summary>
internal sealed class LogReadCache
{
    private readonly ConcurrentDictionary<(string User, string Source), Entry> _Entries = new();

    /// <summary>
    ///     Lines read since <see cref="Since" /> (or "agent missing") at <see cref="ReadAt" />. The absence of an agent is a fact, not a text: the
    ///     sentence is rebuilt on each read, in the person's language.
    /// </summary>
    internal sealed record Entry(DateTimeOffset ReadAt, DateTimeOffset Since, IReadOnlyList<LogEntry> Entries, bool AgentAbsent);

    /// <summary>The kept read if it is younger than <paramref name="reuse" /> and covers the requested period (start at most one minute after).</summary>
    public Entry? Find(string user, string source, DateTimeOffset since, DateTimeOffset now, TimeSpan reuse) =>
        reuse > TimeSpan.Zero && _Entries.TryGetValue((user, source), out var entry) && now - entry.ReadAt < reuse && entry.Since <= since.AddMinutes(1)
            ? entry
            : null;

    /// <summary>
    ///     Key of the kept read of a node (without it, each opening of the Logs re-reads everything): the storage (Loki) already filters,
    ///     the read holds for its filters; its end only counts if it was chosen (more than a minute before now).
    /// </summary>
    public static string NodeKey(string sourceId, LogStoreFilter? filter, DateTimeOffset now) => filter is null
        ? sourceId
        : string.Join('|', sourceId, string.Join('\u001f', filter.Terms.Select(t => t.ToLowerInvariant())), string.Join(',', filter.Levels.Order()),
            string.Join(',', filter.SearchLevels.Order()), filter.Until is { } until && now - until > TimeSpan.FromMinutes(1) ? until.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture) : "");

    public void Store(string user, string source, Entry entry, TimeSpan reuse)
    {
        _Entries[(user, source)] = entry;
        // Cleanup: outdated reads do not stay in memory.
        foreach (var (key, old) in _Entries)
            if (entry.ReadAt - old.ReadAt >= reuse)
                _Entries.TryRemove(key, out _);
    }
}
