using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Multiple-choice question of a job step (pure core): never a question without an action. A step waiting for an answer shows its
///     buttons on the job page, in My tasks and in the Jobs tab, not only in the step tree.
/// </summary>
public static class JobQuestionRules
{
    /// <summary>A question has at least one choice; without one, nobody could answer it.</summary>
    public static bool HasAnswers(IReadOnlyCollection<JobManualChoiceDto>? choices) => choices is { Count: > 0 };

    /// <summary>First step of the job waiting for a multiple-choice answer (buttons to show); null if it waits for none.</summary>
    public static JobStepDto? Waiting(JobDto? job) =>
        job is { IsFinished: false } ? job.Steps.OrderBy(s => s.Index).FirstOrDefault(s => s is { State: JobState.Waiting, Manual: { } m } && HasAnswers(m.Choices)) : null;

    /// <summary>Color of the button of a choice: its own (the buttons of the VM page), otherwise red if it powers off or stops, blue otherwise.</summary>
    public static ActionTone Tone(JobManualChoiceDto choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        return choice.Tone ?? (choice.Danger ? ActionTone.Red : ActionTone.Blue);
    }

    /// <summary>
    ///     "Without an answer, 'Leave it to HA' in 9 min 40": the countdown of a question that has a default choice; null: no default
    ///     choice, or question already answered.
    /// </summary>
    public static string? Countdown(JobManualActionDto manual, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(manual);
        if (manual.Resolution is not null || manual.DefaultAt is not { } at || manual.Choices.FirstOrDefault(c => c.Id == manual.DefaultChoice) is not { } choice)
            return null;
        var left = at - now;
        return left <= TimeSpan.Zero
            ? T("Sans réponse : « {0} » est retenu", choice.Label)
            : T("Sans réponse, « {0} » dans {1}", choice.Label, Remaining(left));
    }

    /// <summary>"9 min 40", "40 s", "2 h 05": the time left, short.</summary>
    public static string Remaining(TimeSpan left)
    {
        if (left < TimeSpan.Zero)
            left = TimeSpan.Zero;
        return left.TotalHours >= 1 ? T("{0} h {1:00}", (int)left.TotalHours, left.Minutes)
            : left.TotalMinutes >= 1 ? T("{0} min {1:00}", left.Minutes, left.Seconds)
            : T("{0} s", left.Seconds);
    }
}
