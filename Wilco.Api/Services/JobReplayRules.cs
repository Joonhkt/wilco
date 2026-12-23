using Entities.Models;

namespace Wilco.Api.Services;

/// <summary>"Fixed, try again": steps of a failed blocking subtask that run again.</summary>
internal static class JobReplayRules
{
    /// <summary>
    ///     Steps to replay, in order: the failed ones (except <see cref="JobStep.NoReplay" /> and steps without definition, job re-read from
    ///     the database), and, behind a replayed failed precondition, those it did not let start (skipped). The failed end check
    ///     is among them; it runs after the others (<see cref="JobStep.Closing" />).
    /// </summary>
    public static IReadOnlyList<int> StepsToReplay(IReadOnlyList<JobStepDto> phaseSteps, IReadOnlyDictionary<int, JobStep> definitions)
    {
        var failed = phaseSteps.Where(s => s.State == JobState.Error && definitions.TryGetValue(s.Index, out var def) && !def.NoReplay)
            .Select(s => s.Index).ToList();
        var guard = failed.Where(i => definitions[i].Guard).Cast<int?>().Min();
        var held = guard is { } first
            ? phaseSteps.Where(s => s.State == JobState.Skipped && s.Index > first && definitions.ContainsKey(s.Index) && s.Manual is null).Select(s => s.Index)
            : [];
        return [.. failed.Concat(held).Distinct().Order()];
    }
}
