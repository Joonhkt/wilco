using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Weight of the subtasks in the general bar of an operation (pure core, tested). A VM transfer takes longer
///     than almost all the other actions: a subtask that moves VMs (evacuate, bring back, migrate) weighs one share per VM, any
///     other subtask one share. VMs counted: its steps once known, otherwise those planned at launch (<see cref="JobPhaseDto.GuestMoves" />),
///     otherwise those of an already computed move of the same group (the return brings back the evacuated VMs), otherwise one share.
/// </summary>
public static class JobWeights
{
    /// <summary>Proxmox tasks of a VM move: a step that starts one makes its subtask a move (job read back from the database).</summary>
    private static readonly HashSet<string> MoveTasks = new(["qmigrate", "vzmigrate", "hamigrate"], StringComparer.Ordinal);

    /// <summary>Weight of each subtask, in the order of <see cref="JobDto.Phases" />; 1 at least for each.</summary>
    public static IReadOnlyList<int> Of(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var weights = new List<int>(job.Phases.Count);
        // Last move with known steps, per group: the estimate of an upcoming move of the same server.
        var lastKnown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var phase in job.Phases)
        {
            var steps = JobPhases.StepsOf(job, phase.Index);
            if (!Moves(phase, steps))
            {
                weights.Add(1);
                continue;
            }

            var group = phase.Group ?? "";
            int weight;
            if (steps.Count > 0)
            {
                weight = steps.Count;
                lastKnown[group] = weight;
            }
            else if (phase.GuestMoves is > 0 and var planned)
                weight = planned;
            else
                weight = lastKnown.GetValueOrDefault(group, 1);
            weights.Add(Math.Max(1, weight));
        }

        return weights;
    }

    /// <summary>The subtask moves VMs: marked as such at launch, or one of its steps has started a migration.</summary>
    public static bool Moves(JobPhaseDto phase, IReadOnlyList<JobStepDto> steps)
    {
        ArgumentNullException.ThrowIfNull(phase);
        ArgumentNullException.ThrowIfNull(steps);
        return phase.GuestMoves is not null || steps.Any(s => s.ProgressUpid is not null || IsMove(s.Upid));
    }

    private static bool IsMove(string? upid) => TaskLinks.FromUpid("", "", upid) is { } task && MoveTasks.Contains(task.Type);

    /// <summary>Share of the subtasks, from 0 to 1, weighted by <see cref="Of(JobDto)" />; <paramref name="counted" /> says which ones to count.</summary>
    public static double Share(JobDto job, Func<JobPhaseDto, bool> counted)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(counted);
        var weights = Of(job);
        var total = weights.Sum();
        if (total == 0)
            return 0;
        var sum = job.Phases.Select((p, i) => counted(p) ? weights[i] : 0).Sum();
        return Math.Clamp(sum / (double)total, 0, 1);
    }

    /// <summary>
    ///     Progress of the running subtask ("x tasks of the current step finished"): finished steps out of its steps; null if there
    ///     is none running or if it has only one step (nothing to follow).
    /// </summary>
    public static (int Done, int Total)? Running(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.IsFinished)
            return null;
        var phase = job.Phases.FirstOrDefault(p => p.State is JobState.Running or JobState.Waiting);
        if (phase is null)
            return null;
        var steps = JobPhases.StepsOf(job, phase.Index);
        if (steps.Count <= 1)
            return null;
        return (steps.Count(s => s.State is JobState.Ok or JobState.Warning or JobState.Error or JobState.Interrupted or JobState.Skipped or JobState.Cancelled), steps.Count);
    }
}
