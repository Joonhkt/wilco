using Entities.Models;

namespace Entities.Services;

/// <summary>Where the collection of a node's tasks stands: resumed from <see cref="Since" />, walked back to <see cref="Oldest" />.</summary>
/// <param name="Since">Start (Unix seconds) from which to read the new tasks again; null: never read.</param>
/// <param name="Oldest">Start of the oldest task read by the walk back; null: walk back not started.</param>
/// <param name="BackfillDone">The walk back has reached the end of what Proxmox keeps.</param>
public sealed record TaskArchiveCursor(long? Since, long? Oldest, bool BackfillDone)
{
    public static readonly TaskArchiveCursor Empty = new(null, null, false);
}

/// <summary>One read of GET /nodes/{node}/tasks: start within [since, until] (bounds included, like Proxmox), start/limit slice.</summary>
public sealed record TaskArchiveRequest(long? Since, long? Until, int Start, int Limit);

/// <summary>
///     Archive of the Proxmox tasks (pure core, tested): wilco keeps the finished tasks of each node well beyond what Proxmox
///     keeps. Collection: the new ones since the last run ("since"), then a walk back towards the oldest ones ("until"), resumed
///     where it had stopped after an interruption; a task already kept is not kept twice. Reading: running tasks read live,
///     finished ones read in the archive and live, merged without duplicates, in slices.
/// </summary>
public static class TaskArchiveRules
{
    /// <summary>
    ///     Collection of a node: the running tasks (<paramref name="active" />: the finished ones not yet filed by Proxmox are kept,
    ///     the running ones hold back the mark), the catch-up from the mark, then the walk back towards the oldest ones; each slice read
    ///     is passed to <paramref name="add" /> (which discards duplicates); the mark is saved after the catch-up and after each slice
    ///     of the walk back: an interruption resumes where it had stopped. Returns the final mark.
    /// </summary>
    public static async Task<TaskArchiveCursor> CollectAsync(TaskArchiveCursor cursor, int size, long passStart,
        Func<CancellationToken, Task<IReadOnlyList<TaskDto>>> active, Func<TaskArchiveRequest, CancellationToken, Task<IReadOnlyList<TaskDto>>> read,
        Func<IReadOnlyList<TaskDto>, CancellationToken, Task> add, Func<TaskArchiveCursor, CancellationToken, Task> save, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentNullException.ThrowIfNull(active);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(add);
        ArgumentNullException.ThrowIfNull(save);
        size = Math.Max(1, size);
        var current = await active(ct);
        var running = current.Where(t => !t.IsFinished).Select(t => t.StartedAt.ToUnixTimeSeconds()).ToList();
        await add(current, ct);

        if (cursor.Since is { } since)
        {
            long? newest = null;
            for (var start = 0;;)
            {
                var page = await read(CatchUp(cursor, start, size), ct);
                await add(page, ct);
                newest = Newest(newest, page);
                if (IsLast(page.Count, size))
                    break;
                start += page.Count;
            }

            // Mark advanced only once the catch-up is over: interrupted on the way, it resumes from the same point.
            cursor = cursor with { Since = NextSince(newest ?? since, running, passStart) };
            await save(cursor, ct);
        }

        if (cursor.BackfillDone)
            return cursor;
        // Walk back bounded by the oldest one already read, fixed for the run (the start/limit slices stay stable).
        var until = cursor.Oldest;
        for (var start = 0;;)
        {
            var page = await read(Backfill(until, start, size), ct);
            await add(page, ct);
            var last = IsLast(page.Count, size);
            cursor = cursor with { Oldest = Oldest(cursor.Oldest, page), Since = cursor.Since ?? NextSince(Newest(null, page), running, passStart), BackfillDone = last };
            await save(cursor, ct);
            if (last)
                return cursor;
            start += page.Count;
        }
    }

    /// <summary>Most recent start of the finished tasks read.</summary>
    public static long? Newest(long? previous, IEnumerable<TaskDto> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var newest = previous;
        foreach (var task in page.Where(t => t.IsFinished))
            newest = Math.Max(newest ?? long.MinValue, task.StartedAt.ToUnixTimeSeconds());
        return newest;
    }

    /// <summary>Reading of the new tasks (catch-up): from the mark, slice by slice.</summary>
    public static TaskArchiveRequest CatchUp(TaskArchiveCursor cursor, int start, int limit)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        return new TaskArchiveRequest(cursor.Since, null, start, Math.Max(1, limit));
    }

    /// <summary>Reading of the walk back: up to the oldest one already read (fixed at the start of the run), slice by slice.</summary>
    public static TaskArchiveRequest Backfill(long? until, int start, int limit) => new(null, until, start, Math.Max(1, limit));

    /// <summary>Incomplete slice: the last one.</summary>
    public static bool IsLast(int count, int limit) => count < Math.Max(1, limit);

    /// <summary>
    ///     Mark of the next catch-up: the most recent start of the finished tasks read (or the time of the run if there is none),
    ///     brought back to the start of the oldest task still running (it will only be kept once finished, with its start time).
    /// </summary>
    public static long NextSince(long? newestFinished, IEnumerable<long> runningStarts, long passStart)
    {
        ArgumentNullException.ThrowIfNull(runningStarts);
        var since = newestFinished ?? passStart;
        foreach (var start in runningStarts)
            since = Math.Min(since, start);
        return since;
    }

    /// <summary>Oldest task read by the walk back: it bounds the rest ("until") after an interruption.</summary>
    public static long? Oldest(long? previous, IEnumerable<TaskDto> page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var oldest = previous;
        foreach (var task in page)
        {
            var start = task.StartedAt.ToUnixTimeSeconds();
            oldest = oldest is { } o ? Math.Min(o, start) : start;
        }

        return oldest;
    }

    /// <summary>Tasks to add to the archive: finished, once each, not already kept.</summary>
    public static IReadOnlyList<TaskDto> Fresh(IEnumerable<TaskDto> read, IReadOnlySet<string> known)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(known);
        return [.. read.Where(t => t.IsFinished && !string.IsNullOrEmpty(t.Upid) && !known.Contains(t.Upid)).DistinctBy(t => t.Upid, StringComparer.Ordinal)];
    }

    /// <summary>Finished task older than the mark (start, then UPID within the same second).</summary>
    public static bool IsOlder(TaskDto task, TaskCursor? cursor)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (cursor is null)
            return true;
        var start = task.StartedAt.ToUnixTimeSeconds();
        return start < cursor.Before || (start == cursor.Before && string.CompareOrdinal(task.Upid, cursor.Upid) < 0);
    }

    /// <summary>Mark that follows a task: the tasks after it in the order (most recent first).</summary>
    public static TaskCursor CursorAfter(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return new TaskCursor(task.StartedAt.ToUnixTimeSeconds(), task.Upid);
    }

    /// <summary>
    ///     Tasks read in Proxmox, plus those the application tracks on these datacenters and that the reading did not return: the cluster
    ///     index only keeps the latest tasks of each node and the archive receives them late, a task just launched was missing
    ///     between the two.
    /// </summary>
    public static IReadOnlyList<TaskDto> WithTracked(IReadOnlyList<TaskDto> live, IEnumerable<TaskDto> tracked, IEnumerable<string> endpointIds)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(endpointIds);
        var read = endpointIds.ToHashSet(StringComparer.Ordinal);
        var seen = live.Select(Key).ToHashSet();
        return [.. live, .. tracked.Where(t => read.Contains(t.DatacenterId) && seen.Add(Key(t)))];
    }

    /// <summary>
    ///     One slice: tasks read live and tasks of the archive merged (once per UPID and per datacenter; the live row
    ///     wins, the name of the VM at the time of the task kept by the archive too), the running ones at the top of the first slice, then
    ///     <paramref name="limit" /> finished ones older than the mark, most recent first. <paramref name="archived" />: the
    ///     <paramref name="limit" /> + 1 most recent of the archive before the mark (the last one tells whether there are more).
    /// </summary>
    public static TaskPageDto Page(IEnumerable<TaskDto> live, IEnumerable<TaskDto> archived, TaskCursor? cursor, int limit)
    {
        ArgumentNullException.ThrowIfNull(live);
        ArgumentNullException.ThrowIfNull(archived);
        limit = Math.Max(1, limit);
        var stored = archived.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
        var merged = live.GroupBy(Key).Select(g => g.First())
            .Select(t => stored.TryGetValue(Key(t), out var a) && a.TargetName is { } name ? t with { TargetName = name } : t)
            .ToList();
        var seen = merged.Select(Key).ToHashSet();
        merged.AddRange(stored.Values.Where(t => !seen.Contains(Key(t))));

        var running = cursor is null ? merged.Where(t => !t.IsFinished).OrderByDescending(t => t.StartedAt).ToList() : [];
        var finished = merged.Where(t => t.IsFinished && IsOlder(t, cursor)).OrderByDescending(t => t.StartedAt).ThenByDescending(t => t.Upid, StringComparer.Ordinal)
            .ToList();
        var kept = finished.Take(limit).ToList();
        return new TaskPageDto { Tasks = [.. running, .. kept], Older = finished.Count > limit ? CursorAfter(kept[^1]) : null };
    }

    /// <summary>
    ///     List displayed after "Show older tasks": the first slice read again (refresh) then the older slices
    ///     already loaded, once per task (the one read again wins).
    /// </summary>
    public static IReadOnlyList<TaskDto> Combine(IReadOnlyList<TaskDto> first, IReadOnlyList<TaskDto> older)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(older);
        var seen = first.Select(Key).ToHashSet();
        return [.. first, .. older.Where(t => seen.Add(Key(t)))];
    }

    /// <summary>Tasks kept too long ("Tasks kept", in days): before this date; 0 days: all kept (null).</summary>
    public static DateTimeOffset? PurgeBefore(long days, DateTimeOffset now) => days > 0 ? now.AddDays(-days) : null;

    private static (string, string) Key(TaskDto task) => (task.DatacenterId, task.Upid);
}
