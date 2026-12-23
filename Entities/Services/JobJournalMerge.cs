using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of the resume of a job: the log from before the resume (in the database) and the one from after (in memory) are merged, in order
///     and without duplicates; the first write after the resume therefore never overwrites the old log.
/// </summary>
public static class JobJournalMerge
{
    /// <summary>
    ///     Events of a step: those of the database then those of the memory, by time (at equal time, the database first), a same event (step,
    ///     time, kind, text) only once; the last <paramref name="max" /> kept.
    /// </summary>
    public static IReadOnlyList<JobJournalEvent> Events(IReadOnlyList<JobJournalEvent> stored, IReadOnlyList<JobJournalEvent> memory, int max)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(memory);
        var seen = new HashSet<(int, DateTimeOffset, JobJournalKind, string)>();
        return [.. stored.Concat(memory)
            .Where(e => seen.Add((e.Step, e.At, e.Kind, e.Text)))
            .Select((e, i) => (e, i)).OrderBy(x => x.e.At).ThenBy(x => x.i).Select(x => x.e)
            .TakeLast(Math.Max(1, max))];
    }

    /// <summary>
    ///     Output of a step: the lines of the database then the new lines of the memory. When the memory already takes up the end of the database
    ///     (log put back in memory at the resume), this overlap is not counted twice; the last <paramref name="max" /> lines kept.
    /// </summary>
    public static IReadOnlyList<string> Output(IReadOnlyList<string> stored, IReadOnlyList<string> memory, int max)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(memory);
        var overlap = 0;
        for (var length = Math.Min(stored.Count, memory.Count); length > 0 && overlap == 0; length--)
            if (stored.Skip(stored.Count - length).SequenceEqual(memory.Take(length), StringComparer.Ordinal))
                overlap = length;
        return [.. stored.Concat(memory.Skip(overlap)).TakeLast(Math.Max(1, max))];
    }
}
