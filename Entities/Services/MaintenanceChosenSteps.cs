using Entities.Models;

namespace Entities.Services;

/// <summary>A step chosen in the wizard (Prepare, Evacuate…), with where it stands in the job.</summary>
/// <param name="Operation">Step of the wizard.</param>
/// <param name="State">State of its subtasks together.</param>
/// <param name="Passed">Skipped at its turn (useless on this server), not left out because the job ended before it.</param>
public sealed record ChosenStep(MaintenanceOperations Operation, JobState State, bool Passed = false);

/// <summary>
///     Steps of a maintenance as the person ticked them in the wizard (pure core, tested): read from the job resume data
///     (never recomputed), in timeline order; the state of each comes from its subtasks (one per server for a cluster).
/// </summary>
public static class MaintenanceChosenSteps
{
    public static IReadOnlyList<ChosenStep> Of(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Tool != ToolIds.Maintenance || MaintenanceResume.Deserialize(job.ResumeData) is not { } data || data.Operations == MaintenanceOperations.None)
            return [];
        var chosen = new List<ChosenStep>();
        foreach (var operation in MaintenancePlanner.Columns.SelectMany(c => c).Where(o => data.Operations.HasFlag(o)))
        {
            var label = MaintenancePlanner.Label(operation);
            var phases = job.Phases.Where(p => JobPhases.ShortLabel(p) == label).ToList();
            var state = Combine([.. phases.Select(p => p.State)], job.IsFinished);
            chosen.Add(new ChosenStep(operation, state, state == JobState.Skipped && phases.All(p => p.Planned)));
        }

        return chosen;
    }

    /// <summary>State of a step from its subtasks: failure first, then running or waiting, then done (all finished), skipped if all were; without a subtask, done if the job is finished.</summary>
    public static JobState Combine(IReadOnlyList<JobState> states, bool jobFinished)
    {
        ArgumentNullException.ThrowIfNull(states);
        if (states.Count == 0)
            return jobFinished ? JobState.Ok : JobState.Pending;
        if (states.Any(s => s is JobState.Error or JobState.Interrupted))
            return JobState.Error;
        if (states.Any(s => s is JobState.Running or JobState.Waiting))
            return JobState.Running;
        if (states.All(s => s == JobState.Skipped))
            return JobState.Skipped;
        if (states.All(s => s is JobState.Ok or JobState.Warning or JobState.Skipped))
            return JobState.Ok;
        return JobState.Pending;
    }
}
