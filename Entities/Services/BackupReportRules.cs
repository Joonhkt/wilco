using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Outcome of a backup run on its page.</summary>
public enum BackupRunVerdict
{
    Missed,
    Running,
    Failed,
    Warning,
    Ok
}

/// <summary>A VM of a run, read from the vzdump log: its outcome, its reason (warning, failure), its duration and what it wrote.</summary>
public sealed record BackupGuestResult(int VmId, BackupGuestState State, string? Message, int? Seconds, long? Bytes);

/// <summary>Summary of a run: successes, warnings, failures.</summary>
public sealed record BackupReportSummary(int Ok, int Warnings, int Failed)
{
    public int Total => Ok + Warnings + Failed;
}

/// <summary>What fills in the mail template of a run ({{…}} fields).</summary>
public sealed record BackupReportModel
{
    public required string Job { get; init; }
    public required string Datacenter { get; init; }
    public string? Target { get; init; }
    public DateTimeOffset Start { get; init; }
    public DateTimeOffset? End { get; init; }
    public long? Bytes { get; init; }
    public BackupReportSummary Summary { get; init; } = new(0, 0, 0);

    /// <summary>VMs to look at (warning, failure), with their name; the successful ones separately.</summary>
    public IReadOnlyList<(string Name, BackupGuestResult Result)> Issues { get; init; } = [];

    public IReadOnlyList<string> Succeeded { get; init; } = [];

    /// <summary>Planned run that did not take place.</summary>
    public bool Missed { get; init; }

    /// <summary>Address of the run's page in wilco (absolute).</summary>
    public string? Link { get; init; }
}

/// <summary>
///     Mail of a backup run (pure core, tested): each VM read from the vzdump log, summary, subject ("Nightly ·
///     Datacenter A: 24 successful, 3 warnings"), text and HTML from a template with {{…}} fields (the default one, or the one from Settings
///     written by hand or suggested by the AI). Values are always escaped.
/// </summary>
public static partial class BackupReportRules
{
    /// <summary>
    ///     Outcome of a run for its page: not started, in progress, failed (a failed VM, or the job failed without reservation), warnings (a VM
    ///     with a warning, or the job marked "with warnings" even if no VM carries the WARN line), successful; like the History tab.
    /// </summary>
    public static BackupRunVerdict RunVerdict(BackupRunDto run, int warnings, int failed)
    {
        ArgumentNullException.ThrowIfNull(run);
        if (run.Missed)
            return BackupRunVerdict.Missed;
        if (run.End is null)
            return BackupRunVerdict.Running;
        if (failed > 0 || (!run.Ok && !run.Warning && warnings == 0))
            return BackupRunVerdict.Failed;
        return warnings > 0 || run.Warning ? BackupRunVerdict.Warning : BackupRunVerdict.Ok;
    }

    /// <summary>The job itself failed, without any VM read (failure before the first VM, unreadable log): a failure to be shown as such.</summary>
    public static bool JobFailed(BackupRunDto run, int guests)
    {
        ArgumentNullException.ThrowIfNull(run);
        return guests == 0 && run is { Missed: false, Ok: false, Warning: false, End: not null };
    }

    /// <summary>
    ///     VMs of a vzdump log, in order: "Starting Backup of VM n" opens a VM, "WARN:" gives it a warning, "ERROR:" (or "Backup of VM n
    ///     failed") marks it failed, "Finished Backup of VM n (hh:mm:ss)" gives its duration; volume written as in <see cref="BackupPlannerRules.Written" />.
    /// </summary>
    public static IReadOnlyList<BackupGuestResult> Guests(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var results = new List<BackupGuestResult>();
        int? vm = null;
        var state = BackupGuestState.Ok;
        string? message = null;
        int? seconds = null;
        var log = new List<string>();

        void Close()
        {
            if (vm is { } id)
                results.Add(new BackupGuestResult(id, state, message, seconds, BackupPlannerRules.Written(log)));
            (vm, state, message, seconds) = (null, BackupGuestState.Ok, null, null);
            log.Clear();
        }

        foreach (var line in lines)
        {
            if (StartingGuest().Match(line) is { Success: true } start)
            {
                Close();
                vm = int.Parse(start.Groups["id"].Value, CultureInfo.InvariantCulture);
                log.Add(line);
                continue;
            }

            if (FailedGuest().Match(line) is { Success: true } failed)
            {
                var id = int.Parse(failed.Groups["id"].Value, CultureInfo.InvariantCulture);
                if (vm != id)
                {
                    Close();
                    vm = id;
                }

                (state, message) = (BackupGuestState.Failed, failed.Groups["why"].Value.Trim());
                continue;
            }

            if (vm is null)
                continue;
            log.Add(line);
            if (line.Contains("ERROR:", StringComparison.Ordinal) && state != BackupGuestState.Failed)
                (state, message) = (BackupGuestState.Failed, line[(line.IndexOf("ERROR:", StringComparison.Ordinal) + 6)..].Trim());
            else if (line.Contains("WARN:", StringComparison.Ordinal) && state == BackupGuestState.Ok)
                (state, message) = (BackupGuestState.Warning, line[(line.IndexOf("WARN:", StringComparison.Ordinal) + 5)..].Trim());
            else if (FinishedGuest().Match(line) is { Success: true } finished)
            {
                // vzdump writes hours without a limit ("25:10:00" beyond one day).
                seconds = int.Parse(finished.Groups["h"].Value, CultureInfo.InvariantCulture) * 3600 + int.Parse(finished.Groups["m"].Value, CultureInfo.InvariantCulture) * 60
                          + int.Parse(finished.Groups["s"].Value, CultureInfo.InvariantCulture);
                Close();
            }
        }

        Close();
        return results;
    }

    public static BackupReportSummary Summary(IEnumerable<BackupGuestResult> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var list = guests.ToList();
        return new BackupReportSummary(list.Count(g => g.State == BackupGuestState.Ok), list.Count(g => g.State == BackupGuestState.Warning),
            list.Count(g => g.State == BackupGuestState.Failed));
    }

    /// <summary>Summary in words: "24 successful, 3 warnings, 1 failure"; "not started"; "no VM" if there are none.</summary>
    public static string SummaryText(BackupReportSummary summary, bool missed)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (missed)
            return Messages.BackupMail_Missed;
        var parts = new List<string>();
        if (summary.Ok > 0)
            parts.Add(Words.Format(summary.Ok, Messages.BackupMail_OneOk, Messages.BackupMail_Ok));
        if (summary.Warnings > 0)
            parts.Add(Words.Format(summary.Warnings, Messages.BackupMail_OneWarning, Messages.BackupMail_Warnings));
        if (summary.Failed > 0)
            parts.Add(Words.Format(summary.Failed, Messages.BackupMail_OneFailed, Messages.BackupMail_Failed));
        return parts.Count == 0 ? Messages.BackupMail_NoGuest : string.Join(", ", parts);
    }

    /// <summary>Subject: "Nightly · Datacenter A: 24 successful, 3 warnings".</summary>
    public static string Subject(BackupReportModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return $"{model.Job} · {model.Datacenter} : {SummaryText(model.Summary, model.Missed)}";
    }

    /// <summary>Should it be sent? Always, or only if there is a warning, a failure or a run that did not start.</summary>
    public static bool ShouldSend(BackupReportModel model, bool onlyProblems)
    {
        ArgumentNullException.ThrowIfNull(model);
        return !onlyProblems || model.Missed || model.Summary.Warnings > 0 || model.Summary.Failed > 0;
    }

    /// <summary>Known fields of a template (help of the Settings page and of the AI).</summary>
    public static readonly IReadOnlyList<string> Fields =
        ["application", "sauvegarde", "datacenter", "destination", "bilan", "periode", "duree", "volume", "chiffres", "a_regarder", "reussies", "lien", "bouton"];

    /// <summary>
    ///     HTML of the mail: the template (empty: the default one) with its fields filled in, values escaped; {{a_regarder}} and {{reussies}} are
    ///     already formatted blocks. An unknown field stays as is.
    /// </summary>
    public static string Html(string? template, BackupReportModel model, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(model);
        // Colors of the default theme from Settings, since the template is written with the previous colors.
        var html = MailPalette.Current.Recolor(string.IsNullOrWhiteSpace(template) ? DefaultTemplate : template);
        var values = Values(model, zone);
        return FieldToken().Replace(html, m => values.TryGetValue(m.Groups["name"].Value, out var value) ? value : m.Value);
    }

    /// <summary>Plain text of the mail (clients without HTML), same information.</summary>
    public static string Text(BackupReportModel model, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(model);
        var text = new StringBuilder();
        text.AppendLine(Subject(model)).AppendLine(Period(model, zone));
        if (model.Bytes is { } bytes)
            text.AppendLine(F(Messages.BackupMail_Written, DisplayFormat.Bytes(bytes)));
        foreach (var (name, result) in model.Issues)
        {
            var vm = result.VmId > 0 ? string.Create(CultureInfo.InvariantCulture, $" (VM {result.VmId})") : "";
            text.AppendLine(CultureInfo.InvariantCulture, $"- {name}{vm} : {result.Message ?? IssueLabel(result.State)}");
        }
        if (model.Succeeded.Count > 0)
            text.AppendLine(F(Messages.BackupMail_SucceededLine, ObjectList.Block(Names(model.Succeeded))));
        if (model.Link is { } link)
            text.AppendLine(link);
        return text.ToString();
    }

    private static Dictionary<string, string> Values(BackupReportModel model, TimeZoneInfo zone)
    {
        static string E(string? text) => Escape(text);
        var issues = new StringBuilder();
        foreach (var (name, result) in model.Issues)
        {
            var background = result.State == BackupGuestState.Failed ? "#FDE8E7" : "#FFFBEB";
            issues.Append(CultureInfo.InvariantCulture,
                $"<div style=\"background:{background};border-radius:10px;padding:10px 12px;margin:0 0 8px\"><b>{E(name)}</b>{(result.VmId > 0 ? $" <span style=\"color:#5F6775\">VM {result.VmId}</span>" : "")}<br>")
                .Append(CultureInfo.InvariantCulture, $"<span style=\"color:#5F6775\">{E(result.Message ?? IssueLabel(result.State))}</span></div>");
        }

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["application"] = E(AppIdentity.Name),
            ["sauvegarde"] = E(model.Job),
            ["datacenter"] = E(model.Datacenter),
            ["destination"] = E(model.Target),
            ["bilan"] = E(SummaryText(model.Summary, model.Missed)),
            ["periode"] = E(Period(model, zone)),
            ["duree"] = E(model.End is { } end ? BackupPlannerRules.Duration((int)Math.Floor((end - model.Start).TotalMinutes)) : "—"),
            ["volume"] = E(model.Bytes is { } bytes ? DisplayFormat.Bytes(bytes) : "—"),
            ["a_regarder"] = issues.Length == 0 ? "" : $"<p style=\"margin:16px 0 8px\"><b>{E(Messages.BackupMail_ToCheck)}</b></p>{issues}",
            ["reussies"] = model.Succeeded.Count == 0 ? "" : $"<p style=\"margin:16px 0 4px\"><b>{E(Messages.BackupMail_Succeeded)}</b></p><p style=\"color:#5F6775;margin:0\">{E(Names(model.Succeeded)).Replace("\n", "<br>", StringComparison.Ordinal)}</p>",
            ["lien"] = E(model.Link ?? ""),
            // "· 3 min · 9.9 GB written", empty for a run that did not start; button to the run's page, absent without a public address.
            ["chiffres"] = model.Missed || model.End is null ? "" : E($" · {Figures(model)}"),
            ["bouton"] = model.Link is { Length: > 0 } link
                ? $"<p style=\"margin:20px 0 0\"><a href=\"{E(link)}\" style=\"display:inline-block;padding:9px 16px;border-radius:10px;background:{MailPalette.Current.Accent};color:#FFFFFF;font-weight:600;text-decoration:none\">{E(Messages.BackupMail_Open)}</a></p>"
                : ""
        };
    }

    /// <summary>"3 min · 9.9 GB written" (the volume if it is known).</summary>
    private static string Figures(BackupReportModel model) =>
        BackupPlannerRules.Duration((int)Math.Floor((model.End!.Value - model.Start).TotalMinutes))
        + (model.Bytes is { } bytes ? " · " + F(Messages.BackupMail_Written, DisplayFormat.Bytes(bytes)) : "");

    /// <summary>Text safe within HTML: &amp;, &lt;, &gt; and quotes escaped, accents kept as is.</summary>
    public static string Escape(string? text) =>
        (text ?? "").Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);

    /// <summary>One name per line; beyond five, the first four then "and 20 more".</summary>
    public static string Names(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return names.Count <= 5 ? ObjectList.Lines(names) : ObjectList.Lines(names.Take(4).Append(F(Messages.Rapport_EtAutres, names.Count - 4)));
    }

    private static string IssueLabel(BackupGuestState state) => state == BackupGuestState.Failed ? Messages.BackupMail_IssueFailed : Messages.BackupMail_IssueWarning;

    private static string Period(BackupReportModel model, TimeZoneInfo zone)
    {
        var start = TimeZoneInfo.ConvertTime(model.Start, zone);
        return model.End is { } end
            ? F(Messages.BackupMail_Period, start.ToString("dd/MM", CultureInfo.InvariantCulture), start.ToString("HH:mm", CultureInfo.InvariantCulture),
                TimeZoneInfo.ConvertTime(end, zone).ToString("HH:mm", CultureInfo.InvariantCulture))
            : F(Messages.BackupMail_PlannedAt, start.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>Default template: navy header, title, summary, what is wrong first, the successful ones on one line, a button.</summary>
    public const string DefaultTemplate = """
        <div style="font-family:Segoe UI,Arial,sans-serif;color:#0E1A2B;background:#EDEFF2;padding:24px">
          <div style="max-width:600px;margin:0 auto;background:#FFFFFF;border-radius:16px;overflow:hidden">
            <div style="background:#0E1A2B;color:#FFFFFF;padding:18px 22px;font-weight:700">{{application}}</div>
            <div style="padding:20px 22px">
              <div style="font-size:20px;font-weight:700">{{sauvegarde}}<span style="color:#BF551C">.</span></div>
              <div style="color:#5F6775">{{datacenter}} · {{destination}} · {{periode}}</div>
              <p style="margin:16px 0 0"><b>{{bilan}}</b>{{chiffres}}</p>
              {{a_regarder}}
              {{reussies}}
              {{bouton}}
            </div>
          </div>
        </div>
        """;

    [GeneratedRegex(@"Starting Backup of VM (?<id>\d+)")]
    private static partial Regex StartingGuest();

    [GeneratedRegex(@"Backup of VM (?<id>\d+) failed - (?<why>.*)$")]
    private static partial Regex FailedGuest();

    [GeneratedRegex(@"Finished Backup of VM \d+ \((?<h>\d+):(?<m>\d{2}):(?<s>\d{2})\)")]
    private static partial Regex FinishedGuest();

    [GeneratedRegex(@"\{\{\s*(?<name>[a-z_]+)\s*\}\}")]
    private static partial Regex FieldToken();
}
