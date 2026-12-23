using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Texts of a job in each language (pure core, tested): title, subtasks (label, description, outcome), steps (label,
///     message), written in the language of whoever starts the job (or of Settings for a background job), then kept in each language
///     (<see cref="ResourceTexts" />) as soon as they appear or change. Each person reads them in their own (banner, Tasks, page, MCP).
///     A job kept before only has its text.
/// </summary>
public static class JobTexts
{
    /// <summary>The job with the languages of each of its texts, recomputed for those that have changed.</summary>
    public static JobDto InEachLanguage(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var title = ResourceTexts.Refresh(job.Title, job.TitleTexts);
        var steps = job.Steps.Any(Stale) ? job.Steps.Select(InEachLanguage).ToList() : job.Steps;
        var phases = job.Phases.Any(Stale) ? job.Phases.Select(InEachLanguage).ToList() : job.Phases;
        return ReferenceEquals(title, job.TitleTexts) && ReferenceEquals(steps, job.Steps) && ReferenceEquals(phases, job.Phases)
            ? job
            : job with { TitleTexts = title, Steps = steps, Phases = phases };
    }

    public static JobStepDto InEachLanguage(JobStepDto step)
    {
        ArgumentNullException.ThrowIfNull(step);
        return Stale(step)
            ? step with { LabelTexts = ResourceTexts.Refresh(step.Label, step.LabelTexts), MessageTexts = ResourceTexts.Refresh(step.Message, step.MessageTexts) }
            : step;
    }

    public static JobPhaseDto InEachLanguage(JobPhaseDto phase)
    {
        ArgumentNullException.ThrowIfNull(phase);
        return Stale(phase)
            ? phase with
            {
                LabelTexts = ResourceTexts.Refresh(phase.Label, phase.LabelTexts),
                DescriptionTexts = ResourceTexts.Refresh(phase.Description, phase.DescriptionTexts),
                MessageTexts = ResourceTexts.Refresh(phase.Message, phase.MessageTexts)
            }
            : phase;
    }

    private static bool Stale(JobStepDto step) => Stale(step.Label, step.LabelTexts) || Stale(step.Message, step.MessageTexts);

    private static bool Stale(JobPhaseDto phase) =>
        Stale(phase.Label, phase.LabelTexts) || Stale(phase.Description, phase.DescriptionTexts) || Stale(phase.Message, phase.MessageTexts);

    /// <summary>
    ///     To be recomputed: languages that are no longer those of the text, or a text without languages (never computed, or not recognized: the answer
    ///     is kept in memory by <see cref="ResourceTexts" />).
    /// </summary>
    private static bool Stale(string? text, IReadOnlyDictionary<string, string>? texts) =>
        text is null ? texts is not null : texts is null || !texts.Values.Contains(text, StringComparer.Ordinal);
}
