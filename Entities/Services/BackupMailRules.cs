using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Mail for backup runs (pure core, tested): which runs to send, to whom, and the template of a run.</summary>
public static class BackupMailRules
{
    /// <summary>
    ///     Runs to process: scheduled (not unscheduled), finished or not started, no older than <paramref name="window" />, and not
    ///     processed yet (key: datacenter, backup, planned time).
    /// </summary>
    public static IReadOnlyList<BackupRunDto> Due(IEnumerable<BackupRunDto> runs, IReadOnlySet<string> handled, DateTimeOffset now, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(handled);
        return
        [
            .. runs.Where(r => !r.Manual && (r.Missed ? r.ScheduledAt : r.End) is { } at && at >= now - window && at <= now && !handled.Contains(Key(r)))
                .OrderBy(r => r.Missed ? r.ScheduledAt : r.End)
        ];
    }

    /// <summary>
    ///     How long a processed run stays known: the scheduler history plus one day, and never less than two windows
    ///     (the list of already processed runs is read over two windows).
    /// </summary>
    public static TimeSpan Retention(long historyDays, TimeSpan window)
    {
        var history = TimeSpan.FromDays(historyDays + 1);
        var twice = window + window;
        return history > twice ? history : twice;
    }

    /// <summary>
    ///     Key of a run, stable even if the backup schedule changes: the UPID of its first task; for a run that did not start, its
    ///     backup and its planned time (Unix seconds).
    /// </summary>
    public static string Key(BackupRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return FirstUpid(run) is { } upid
            ? $"{run.DatacenterId}/{upid}"
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{run.DatacenterId}/{run.JobId}/{run.ScheduledAt.ToUnixTimeSeconds()}");
    }

    /// <summary>UPID of the first task of the run (link from the mail to its page); null for a run that did not start.</summary>
    public static string? FirstUpid(BackupRunDto run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run.Missed ? null : run.Tasks.OrderBy(t => t.Start).ThenBy(t => t.Upid, StringComparer.Ordinal).FirstOrDefault()?.Upid;
    }

    /// <summary>Configured recipients: addresses separated by commas, semicolons or spaces, no duplicates.</summary>
    public static IReadOnlyList<string> Recipients(string? setting) =>
        [.. (setting ?? "").Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Sample run for the template preview (Settings): one night with successes, a warning and a failure.</summary>
    public static BackupReportModel Sample(DateTimeOffset now) => new()
    {
        Job = "Nocturne", Datacenter = "Paris", Target = "PBS Paris", Start = now.AddHours(-5), End = now.AddHours(-3).AddMinutes(-18),
        Bytes = 182_000_000_000, Summary = new BackupReportSummary(24, 1, 1),
        Issues =
        [
            ("compta2", new BackupGuestResult(112, BackupGuestState.Failed, Entities.Localization.Text.T("disque plein sur le datastore"), null, null)),
            ("crm", new BackupGuestResult(118, BackupGuestState.Warning, Entities.Localization.Text.T("agent invité absent : sauvegarde sans gel du système de fichiers"), 240, 3_000_000_000))
        ],
        Succeeded = ["ad1", "ad2", "web1", "web2", "sql1", .. Enumerable.Range(1, 19).Select(i => $"vm{i}")], Link = "#"
    };

    /// <summary>What fills in the mail of a run: summary of the VMs (those to look at first), volume, link.</summary>
    public static BackupReportModel Model(BackupRunReportDto report, string? link)
    {
        ArgumentNullException.ThrowIfNull(report);
        var run = report.Run;
        var guests = report.Guests;
        var issues = guests.Where(g => g.State != BackupGuestState.Ok)
            .Select(g => (g.Name, new BackupGuestResult(g.VmId, g.State, g.Message, g.Seconds, g.Bytes))).ToList();
        var failed = guests.Count(g => g.State == BackupGuestState.Failed);
        // A failed task without any VM read (unreadable log, failure before the first VM) counts as a failure, with the reason from the job; "WARNINGS: n" is not one.
        if (guests.Count == 0 && !run.Missed && run.End is not null && BackupPlannerRules.IsFailure(run))
        {
            failed = 1;
            issues.Add((Messages.BackupMail_JobIssue, new BackupGuestResult(0, BackupGuestState.Failed, run.Error ?? (report.Problems.Count > 0 ? report.Problems[0] : null) ?? run.Status, null, null)));
        }
        var bytes = run.Bytes ?? (guests.Any(g => g.Bytes is not null) ? guests.Sum(g => g.Bytes ?? 0) : null);
        return new BackupReportModel
        {
            Job = report.JobName ?? run.JobId, Datacenter = report.DatacenterName, Target = report.Target, Start = run.Missed ? run.ScheduledAt : run.Start,
            End = run.Missed ? null : run.End, Bytes = run.Missed ? null : bytes,
            Summary = new BackupReportSummary(guests.Count(g => g.State == BackupGuestState.Ok), guests.Count(g => g.State == BackupGuestState.Warning), failed),
            Issues = issues, Succeeded = [.. guests.Where(g => g.State == BackupGuestState.Ok).Select(g => g.Name)], Missed = run.Missed, Link = link
        };
    }

    /// <summary>Outcome of a run for the report mail: not started, failed, with warnings, successful.</summary>
    public static ReportRunResult Result(BackupReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model switch
        {
            { Missed: true } => ReportRunResult.Missed,
            { Summary.Failed: > 0 } => ReportRunResult.Failed,
            { Summary.Warnings: > 0 } => ReportRunResult.Warning,
            _ => ReportRunResult.Ok
        };
    }

    /// <summary>
    ///     Title of the immediate alert for a run: the summary, then the failed VMs with their cause (three at most), so that the alert
    ///     stands on its own.
    /// </summary>
    public static string AlertTitle(BackupReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var failed = model.Issues.Where(i => i.Result.State == BackupGuestState.Failed).Take(_AlertGuests)
            .Select(i => $"{ResourceTexts.InViewerLanguage(i.Name)}{(i.Result.VmId > 0 ? $" (VM {i.Result.VmId})" : "")} : {TaskDisplay.ShortCause(i.Result.Message) ?? Cut(i.Result.Message ?? Messages.BackupMail_IssueFailed)}").ToList();
        return failed.Count == 0 ? BackupReportRules.Subject(model) : $"{BackupReportRules.Subject(model)} · {string.Join(Words.Semicolon, failed)}";
    }

    /// <summary>Most failed VMs named by the alert title.</summary>
    private const int _AlertGuests = 3;

    private static string Cut(string text) => text.Length > 140 ? text[..140] + "." : text;

    /// <summary>
    ///     The immediate alert says everything about the run: three failed VMs at most, all named with their cause, without a warning or a run
    ///     that did not start (a failed VM the alert does not name, or a warning, can only be read in the summary).
    /// </summary>
    public static bool AlertCovers(BackupReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model is { Missed: false, Summary: { Failed: > 0 and <= _AlertGuests, Warnings: 0 } }
               && model.Issues.Count(i => i.Result.State == BackupGuestState.Failed) == model.Summary.Failed;
    }

    /// <summary>
    ///     Recipients of the summary mail: those set in "Backup mail", otherwise the mail settings' recipients (as when sending); when the
    ///     immediate mail alert has already said everything (<see cref="AlertCovers" />), without those it notified, address by address: an
    ///     address in both lists receives one mail per failed run, not two within a second. Empty: nothing to send.
    /// </summary>
    public static IReadOnlyList<string> BilanRecipients(IReadOnlyList<string> own, IReadOnlyList<string> itRecipients, bool alertCoversTheRun)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(itRecipients);
        var to = own.Count > 0 ? own : itRecipients;
        return alertCoversTheRun ? [.. to.Where(address => !itRecipients.Contains(address, StringComparer.OrdinalIgnoreCase))] : [.. to];
    }

    /// <summary>Settings › Notifications event of a run: not started, failed, with warnings; null if it went well.</summary>
    public static string? Event(BackupReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return model switch
        {
            { Missed: true } => NotificationCatalog.BackupMissed,
            { Summary.Failed: > 0 } => NotificationCatalog.BackupFailed,
            { Summary.Warnings: > 0 } => NotificationCatalog.BackupWarnings,
            _ => null
        };
    }
}
