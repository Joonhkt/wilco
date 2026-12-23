using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Where the log of a migration request to HA stands.</summary>
internal enum HaJournalPhase
{
    /// <summary>Not a successful HA request: the task log is shown as is.</summary>
    NotApplicable,

    /// <summary>Request done, the real migration is not yet started by the HA manager.</summary>
    Waiting,

    /// <summary>Nothing appeared after the delay: HA has probably refused (message, without blocking).</summary>
    NotStarted,

    /// <summary>The real migration (qmigrate / vzmigrate) is found: its log follows that of the request.</summary>
    Followed
}

/// <summary>
///     Log of a migration of a VM under HA (pure core, tested). The "hamigrate" (or "harelocate") task only asks; the
///     HA manager then starts on the source node the real "qmigrate" task ("vzmigrate" for a container) of the same VM number, which
///     carries the real log. The log view chains the two, separated by a "Migration started by HA" line.
/// </summary>
internal static class HaMigrationJournal
{
    /// <summary>
    ///     The migration task started by HA for this request: same VM number, type qmigrate / vzmigrate, started from the request on
    ///     (same second included) and at most <paramref name="window" /> after it, before any other HA request of this VM; the one closest
    ///     to the request. Null if it is not (yet) in the list.
    /// </summary>
    public static PveTaskListItem? FindMigration(Upid request, IEnumerable<PveTaskListItem> tasks, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(tasks);
        if (request.Id is not { } id)
            return null;
        var from = request.StartTime.ToUnixTimeSeconds();
        var until = from + (long)window.TotalSeconds;
        var all = tasks.Where(t => t.Id == id && t.Upid is not null).ToList();
        // A more recent HA request of the same VM: the migrations that follow are its own.
        var nextRequest = all.Where(t => GuestSheetRules.IsHaRequest(t.Type) && t.Upid != null && (t.StartTime ?? 0) > from)
            .Select(t => t.StartTime!.Value).DefaultIfEmpty(long.MaxValue).Min();
        return all
            .Where(t => HaMigrationRules.IsMigrationTask(t.Type) && t.StartTime is { } start && start >= from && start <= until && start < nextRequest)
            .OrderBy(t => t.StartTime)
            .FirstOrDefault();
    }

    /// <summary>Phase of the log: to be read from the request (type, state) and from what the task list gave.</summary>
    public static HaJournalPhase Phase(Upid request, TaskState requestState, PveTaskListItem? migration, DateTimeOffset now, TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Request refused or in progress: nothing to chain (HA has not yet taken the request, or has rejected it).
        if (!GuestSheetRules.IsHaRequest(request.Type) || requestState is not (TaskState.Ok or TaskState.Warning))
            return HaJournalPhase.NotApplicable;
        if (migration is not null)
            return HaJournalPhase.Followed;
        return now - request.StartTime < wait ? HaJournalPhase.Waiting : HaJournalPhase.NotStarted;
    }

    /// <summary>
    ///     Displayed lines: log of the request, then (depending on the phase) the separator line and the log of the real migration, or the
    ///     waiting / not found message. <paramref name="migrationLines" />: null as long as the migration is not read.
    /// </summary>
    public static IReadOnlyList<string> Compose(IReadOnlyList<string> requestLines, HaJournalPhase phase, IReadOnlyList<string>? migrationLines, TimeSpan wait)
    {
        ArgumentNullException.ThrowIfNull(requestLines);
        switch (phase)
        {
            case HaJournalPhase.Waiting:
                return [.. requestLines, Messages.Task_HaJournal_Waiting];
            case HaJournalPhase.NotStarted:
                return [.. requestLines, F(Messages.Task_HaJournal_NotStarted, (int)Math.Ceiling(wait.TotalMinutes))];
            case HaJournalPhase.Followed when migrationLines is not null:
                return [.. requestLines, Messages.Task_HaJournal_Separator, .. migrationLines];
            default:
                return requestLines;
        }
    }

    /// <summary>
    ///     Displayed state: "running" as long as the migration is not started (the log is read again); that of the real migration as soon as
    ///     it is found; otherwise that of the request.
    /// </summary>
    public static TaskState State(HaJournalPhase phase, TaskState requestState, TaskState? migrationState) => phase switch
    {
        HaJournalPhase.Waiting => TaskState.Running,
        HaJournalPhase.Followed when migrationState is { } state => state,
        _ => requestState
    };
}
