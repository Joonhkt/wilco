using Entities.Models;

namespace Entities.Services;

/// <summary>A step chosen in the wizard (Prepare, Evacuate…), with where it stands in the job.</summary>
public sealed record ChosenStep(MaintenanceOperations Operation, JobState State);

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
            var states = job.Phases.Where(p => JobPhases.ShortLabel(p) == label).Select(p => p.State).ToList();
            chosen.Add(new ChosenStep(operation, Combine(states, job.IsFinished)));
        }

        return chosen;
    }

    /// <summary>State of a step from its subtasks: failure first, then running or waiting, then done (all finished); without a subtask, done if the job is finished.</summary>
    public static JobState Combine(IReadOnlyList<JobState> states, bool jobFinished)
    {
        ArgumentNullException.ThrowIfNull(states);
        if (states.Count == 0)
            return jobFinished ? JobState.Ok : JobState.Pending;
        if (states.Any(s => s is JobState.Error or JobState.Interrupted))
            return JobState.Error;
        if (states.Any(s => s is JobState.Running or JobState.Waiting))
            return JobState.Running;
        if (states.All(s => s is JobState.Ok or JobState.Warning or JobState.Skipped))
            return JobState.Ok;
        return JobState.Pending;
    }
}
