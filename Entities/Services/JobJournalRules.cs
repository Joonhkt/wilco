using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Rules of the log of a step (pure core): a wait is said once there, as long as it does not change.</summary>
public static class JobJournalRules
{
    /// <summary>Log line for an ongoing wait: "Waiting: {raison} ({mesure})". The reason alone is not written in addition.</summary>
    public static string WatchLine(JobWatchDto watch)
    {
        ArgumentNullException.ThrowIfNull(watch);
        return string.Format(CultureInfo.CurrentCulture, Messages.Journal_Watch, watch.Reason, watch.Measure);
    }

    /// <summary>
    ///     True if <paramref name="entry" /> repeats the last event of the same kind of the step. A wait (measurement read again every 15 s)
    ///     is compared to the last wait event, even if another event slipped in meanwhile; the other kinds, to the very last one.
    /// </summary>
    public static bool IsRepeat(IReadOnlyList<JobJournalEvent> events, JobJournalEvent entry)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(entry);
        for (var i = events.Count - 1; i >= 0; i--)
        {
            // A wait is compared to the last wait; another kind, to the very last event only.
            if (events[i].Kind != entry.Kind && entry.Kind == JobJournalKind.Watch)
                continue;
            return events[i].Kind == entry.Kind && events[i].Text == entry.Text;
        }

        return false;
    }
}
