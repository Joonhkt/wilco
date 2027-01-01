using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     wilco log of a job, of a subtask or of a step: pure core. It assembles, in order and timestamped, what the step
///     did: start, kept events (messages, wait measurements, retries), Proxmox task started (UPID, dated from the UPID), manual action
///     requested then answer (who, what), summarized technical output, end. All text goes through the secret masking
///     (<see cref="AiExplainRules.RedactSecrets" />). A job from before the log keeps its own: everything that comes from the step fields
///     is deduced, without a kept event.
/// </summary>
public static class JobJournal
{
    /// <summary>Output lines kept at the head then at the tail of a summary; beyond their sum, the middle is omitted.</summary>
    public const int OutputHead = 4;

    public const int OutputTail = 12;

    /// <summary>Length beyond which a line is cut (an SSH output can fit on one giant line).</summary>
    public const int MaxLineLength = 400;

    /// <summary>Steps whose log is wanted: <paramref name="step" /> alone, or those of <paramref name="phase" />, or all.</summary>
    public static IReadOnlyList<JobStepDto> Select(JobDto job, int? step, int? phase)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.Where(s => (step is null || s.Index == step) && (phase is null || s.Phase == phase)).OrderBy(s => s.Index).ToList();
    }

    /// <summary>
    ///     Log of the chosen steps. <paramref name="events" /> and <paramref name="outputs" /> are indexed by step number;
    ///     <paramref name="labelled" />: the step label precedes its lines (log of several steps).
    /// </summary>
    public static JobJournalDto Assemble(JobDto job, IReadOnlyList<JobStepDto> steps, IReadOnlyDictionary<int, IReadOnlyList<JobJournalEvent>> events,
        IReadOnlyDictionary<int, IReadOnlyList<string>> outputs, bool labelled, int? phase = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(steps);
        var lines = new List<JobJournalLineDto>();
        if (phase is { } index && job.Phases.FirstOrDefault(p => p.Index == index) is { } ph)
        {
            if (ph.StartedAt is not null)
                lines.Add(Line(ph.StartedAt, -1, "", JobJournalKind.Start, ph.Label));
            if (ph.ContinuedBy is { Length: > 0 } by)
                lines.Add(Line(ph.EndedAt ?? ph.StartedAt, -1, "", JobJournalKind.Decision, string.Format(CultureInfo.CurrentCulture, Messages.Journal_PhaseContinued, by)));
        }

        foreach (var step in steps)
        {
            var mine = events.TryGetValue(step.Index, out var stored) ? stored : [];
            var output = outputs.TryGetValue(step.Index, out var raw) ? raw : [];
            lines.AddRange(OfStep(step, mine, output, labelled));
        }

        if (phase is { } p && job.Phases.FirstOrDefault(x => x.Index == p) is { Message.Length: > 0 } done)
            lines.Add(Line(done.EndedAt, -1, "", JobJournalKind.End, string.Format(CultureInfo.CurrentCulture, Messages.Journal_PhaseMessage, done.Message)));
        return new JobJournalDto { Lines = lines, Running = !job.IsFinished };
    }

    /// <summary>Lines of a step: start, events and deduced ones sorted by time, summarized output, end.</summary>
    public static IReadOnlyList<JobJournalLineDto> OfStep(JobStepDto step, IReadOnlyList<JobJournalEvent> events, IReadOnlyList<string> output, bool labelled)
    {
        ArgumentNullException.ThrowIfNull(step);
        var label = labelled ? step.Label : "";
        var timed = new List<JobJournalLineDto>();
        foreach (var e in events)
            timed.Add(Line(e.At, step.Index, label, e.Kind, e.Text, e.Upid));
        if (!string.IsNullOrWhiteSpace(step.Upid))
            timed.Add(Line(UpidStart(step.Upid) ?? step.StartedAt, step.Index, label, JobJournalKind.Task, Messages.Journal_TaskStarted, step.Upid));
        if (!string.IsNullOrWhiteSpace(step.ProgressUpid) && step.ProgressUpid != step.Upid)
            timed.Add(Line(UpidStart(step.ProgressUpid) ?? step.StartedAt, step.Index, label, JobJournalKind.Task, Messages.Journal_ProgressTask, step.ProgressUpid));
        if (step.Manual is { } manual)
            timed.AddRange(OfManual(step, manual, label));

        var result = new List<JobJournalLineDto>();
        if (step.StartedAt is { } started)
            result.Add(Line(started, step.Index, label, JobJournalKind.Start, Messages.Journal_Started));
        // Stable sort: two lines of the same second keep the order in which they were written.
        result.AddRange(timed.Select((l, i) => (l, i)).OrderBy(x => x.l.At ?? DateTimeOffset.MinValue).ThenBy(x => x.i).Select(x => x.l));
        // Running step: sliding window (the mention first, the last lines below); finished: complete abridged version.
        result.AddRange(step.EndedAt is null ? SummarizeLive(output, step.Index, label) : Summarize(output, step.Index, label));
        if (step.EndedAt is { } ended)
        {
            // Skipped by a person, sometimes while it ran: never "not started".
            var state = JobRules.WasPassed(step) ? Messages.Journal_State_Passed : StateText(step.State);
            result.Add(Line(ended, step.Index, label, JobJournalKind.End,
                string.IsNullOrWhiteSpace(step.Message)
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Journal_Ended, state)
                    : string.Format(CultureInfo.CurrentCulture, Messages.Journal_EndedWith, state, step.Message)));
        }

        return result;
    }

    private static IEnumerable<JobJournalLineDto> OfManual(JobStepDto step, JobManualActionDto manual, string label)
    {
        var asked = manual.RequestedAt ?? step.StartedAt;
        yield return Line(asked, step.Index, label, JobJournalKind.Decision, string.Format(CultureInfo.CurrentCulture, Messages.Journal_ManualAsked, manual.Instruction));
        if (!string.IsNullOrWhiteSpace(manual.Command))
            yield return Line(asked, step.Index, label, JobJournalKind.Decision, string.Format(CultureInfo.CurrentCulture, Messages.Journal_ManualCommand, manual.Command));
        if (manual.Resolution is not { } resolution)
            yield break;
        var who = string.IsNullOrWhiteSpace(manual.ResolvedBy) ? "" : manual.ResolvedBy;
        // Answer to a multiple-choice question: ONE line (who, which option), never "done", which is the text of a manual step.
        string text;
        if (resolution == JobManualResolution.Done && !string.IsNullOrWhiteSpace(manual.Choice))
        {
            var choice = manual.Choices.FirstOrDefault(c => c.Id == manual.Choice)?.Label ?? manual.Choice;
            text = string.Format(CultureInfo.CurrentCulture, Messages.Journal_ManualChoice, who, choice);
        }
        else
            text = resolution switch
            {
                JobManualResolution.Skipped => string.Format(CultureInfo.CurrentCulture, Messages.Journal_ManualSkipped, who),
                JobManualResolution.Detected => Messages.Journal_ManualDetected,
                _ => string.Format(CultureInfo.CurrentCulture, Messages.Journal_ManualDone, who)
            };
        yield return Line(manual.ResolvedAt, step.Index, label, JobJournalKind.Decision, text);
    }

    /// <summary>Summarized technical output: the header with the number of lines, the first ones, "N lines omitted" (at least 2), the last ones.</summary>
    public static IReadOnlyList<JobJournalLineDto> Summarize(IReadOnlyList<string> output, int step, string label)
    {
        ArgumentNullException.ThrowIfNull(output);
        var kept = output.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (kept.Count == 0)
            return [];
        var result = new List<JobJournalLineDto>
        {
            Line(null, step, label, JobJournalKind.Output,
                kept.Count == 1 ? Messages.Journal_OutputHeaderOne : string.Format(CultureInfo.CurrentCulture, Messages.Journal_OutputHeader, kept.Count))
        };
        // No abridging for a single hidden line ("1 line omitted" would hide more than it says): everything is shown up to there, then
        // the abridged version always keeps the same order: the first lines, the mention, the last ones.
        if (kept.Count <= OutputHead + OutputTail + 1)
            result.AddRange(kept.Select(l => Line(null, step, label, JobJournalKind.Output, l)));
        else
        {
            result.AddRange(kept.Take(OutputHead).Select(l => Line(null, step, label, JobJournalKind.Output, l)));
            result.Add(Line(null, step, label, JobJournalKind.Output, string.Format(CultureInfo.CurrentCulture, Messages.Journal_OutputOmitted, kept.Count - OutputHead - OutputTail)));
            result.AddRange(kept.TakeLast(OutputTail).Select(l => Line(null, step, label, JobJournalKind.Output, l)));
        }

        return result;
    }

    /// <summary>
    ///     Technical output of a RUNNING step: the header, "N lines omitted" first (at least 2), then only the last lines in order.
    ///     Sliding window: nothing piles up under the mention when the output grows (the "heads, mention, tails" abridged version is that of
    ///     a finished step).
    /// </summary>
    public static IReadOnlyList<JobJournalLineDto> SummarizeLive(IReadOnlyList<string> output, int step, string label)
    {
        ArgumentNullException.ThrowIfNull(output);
        var kept = output.Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (kept.Count <= OutputTail + 1)
            return Summarize(kept, step, label);
        return
        [
            Line(null, step, label, JobJournalKind.Output, string.Format(CultureInfo.CurrentCulture, Messages.Journal_OutputHeader, kept.Count)),
            Line(null, step, label, JobJournalKind.Output, string.Format(CultureInfo.CurrentCulture, Messages.Journal_OutputOmitted, kept.Count - OutputTail)),
            .. kept.TakeLast(OutputTail).Select(l => Line(null, step, label, JobJournalKind.Output, l))
        ];
    }

    /// <summary>Start of the task, read in its UPID ("UPID:node:pid:pstart:start in hexadecimal:…"); null if the UPID is not readable.</summary>
    public static DateTimeOffset? UpidStart(string? upid)
    {
        var parts = upid?.Split(':');
        if (parts is not { Length: > 5 } || parts[0] != "UPID")
            return null;
        // PBS: one more task identifier before the start (like JobRules.StepTask).
        return long.TryParse(parts[parts.Length >= 10 ? 5 : 4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var seconds) && seconds is > 0 and < 253_402_300_799
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;
    }

    /// <summary>Log to copy for a ticket: the title, a blank line, then "time  [step]  text" (UPID following); the next lines of a message are indented under its first one.</summary>
    public static string CopyText(string title, JobJournalDto journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        var lines = journal.Lines.Select(l => string.Join("  ", new[]
        {
            l.At is { } at ? at.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "        ",
            l.StepLabel.Length > 0 ? "[" + l.StepLabel + "]" : "",
            l.Text.ReplaceLineEndings("\n          "),
            l.Upid ?? ""
        }.Where(p => p.Length > 0)));
        return $"{title}\n\n{string.Join('\n', lines)}";
    }

    /// <summary>Text of a step state, for the end line.</summary>
    public static string StateText(JobState state) => state switch
    {
        JobState.Ok => Messages.Journal_State_Ok,
        JobState.Warning => Messages.Journal_State_Warning,
        JobState.Error => Messages.Journal_State_Error,
        JobState.Skipped => Messages.Journal_State_Skipped,
        JobState.Cancelled => Messages.Journal_State_Cancelled,
        JobState.Interrupted => Messages.Journal_State_Interrupted,
        JobState.Waiting => Messages.Journal_State_Waiting,
        JobState.Running => Messages.Journal_State_Running,
        _ => Messages.Journal_State_Pending
    };

    /// <summary>Log line: text masked (never a secret) and cut. An output line stays one line; a message keeps one object per line.</summary>
    private static JobJournalLineDto Line(DateTimeOffset? at, int step, string label, JobJournalKind kind, string text, string? upid = null)
    {
        var clean = AiExplainRules.RedactSecrets(text ?? "").ReplaceLineEndings(kind == JobJournalKind.Output ? " " : "\n");
        if (clean.Length > MaxLineLength)
            clean = clean[..MaxLineLength];
        return new JobJournalLineDto { At = at, Step = step, StepLabel = label, Kind = kind, Text = clean, Upid = upid };
    }
}
