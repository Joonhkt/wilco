using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;

namespace Entities.Services;

/// <summary>What "Skip" does to a step that moves a VM or a disk, depending on where it is.</summary>
public enum JobPassMode
{
    /// <summary>Nothing: step that cannot be skipped, or already finished (or waiting for an answer, which has its own buttons).</summary>
    None,

    /// <summary>Waiting for its turn: it is not started, marked "skipped", the job continues.</summary>
    BeforeStart,

    /// <summary>Running: the Proxmox task is stopped, then the step waits for the VM to be settled back on its source.</summary>
    StopTask
}

/// <summary>What a skippable step moves.</summary>
public enum JobPassKind
{
    /// <summary>A VM (migration).</summary>
    Guest,

    /// <summary>A disk (move to another storage).</summary>
    Disk
}

/// <summary>"Skip" a VM or a disk of a job (pure core, tested): when, how, and the sentence that stays in the step.</summary>
public static partial class JobPassRules
{
    /// <summary>"Skip" is offered as long as the skippable step is not finished: waiting for its turn, or running.</summary>
    /// <param name="state">State of the step.</param>
    /// <param name="passable">The step moves a VM or a disk (<see cref="JobStepDto.CanPass" />).</param>
    public static JobPassMode Decide(JobState state, bool passable) =>
        !passable ? JobPassMode.None : state switch
        {
            JobState.Pending => JobPassMode.BeforeStart,
            JobState.Running => JobPassMode.StopTask,
            _ => JobPassMode.None
        };

    /// <summary>Must it be confirmed before skipping? Yes when the task is running (it is stopped), no while waiting (one click).</summary>
    public static bool NeedsConfirm(JobState state) => state == JobState.Running;

    /// <summary>
    ///     Sentence of "Skip" followed by the reason that led to it: the question asked by the step (migration failure,
    ///     VM that does not leave) is no longer erased by "Skipped by…: stays on…". Nothing to add without a pending question.
    /// </summary>
    public static string WithCause(string message, JobManualActionDto? asked) =>
        asked is { Choice: null, Instruction.Length: > 0 }
            ? message + string.Format(System.Globalization.CultureInfo.CurrentCulture, Entities.Resources.Messages.Jobs_Pass_Cause,
                asked.Instruction.Trim().TrimEnd('.', ' '))
            : message;

    /// <summary>
    ///     Task to stop: the real migration when HA drives it (<see cref="JobStepDto.ProgressUpid" />), otherwise that of the step; null:
    ///     no task started (the step is still waiting for the VM), there is only the wait to interrupt.
    /// </summary>
    public static string? TaskToStop(string? upid, string? progressUpid) =>
        !string.IsNullOrWhiteSpace(progressUpid) ? progressUpid : !string.IsNullOrWhiteSpace(upid) ? upid : null;

    /// <summary>
    ///     Can the task known by the tracking be stopped? Finished (previous attempt, during the question or the wait between two attempts): no,
    ///     only the wait is cut; running or unknown to the tracking: yes.
    /// </summary>
    /// <param name="known">State of the task in the tracking; null: unknown.</param>
    public static bool MayStop(TaskState? known) => known is null or TaskState.Running;

    /// <summary>
    ///     Function that opens "Skip": the one that started the job (node maintenance, or tools: Rebalance, Move disks,
    ///     Evacuate, Reintegrate).
    /// </summary>
    /// <param name="tool">Tool of the job (<see cref="ToolIds" />).</param>
    public static string Capability(string? tool) => tool == ToolIds.Maintenance ? Capabilities.NodesMaintenance : Capabilities.Tools;

    /// <summary>
    ///     The stopped task says that Proxmox cleaned up what it had copied to the target: its abort lines ("aborting phase 2 - cleanup
    ///     resources", "migrate_cancel", "Cancelling block job"), without a line saying that the cleanup failed (copy left behind, deletion
    ///     failed).
    /// </summary>
    /// <param name="lines">End of the task log.</param>
    public static bool CleanupSignalled(IEnumerable<string> lines)
    {
        var all = lines.ToList();
        return all.Any(l => CleanupLine().IsMatch(l)) && !all.Any(l => CleanupFailedLine().IsMatch(l));
    }

    [GeneratedRegex(@"aborting phase \d+ - cleanup resources|\bmigrate_cancel\b|Cancelling block job", RegexOptions.IgnoreCase)]
    private static partial Regex CleanupLine();

    [GeneratedRegex(@"stale volume|(remov|free|delet|clean)\w*\b.*\bfailed|failed to (remove|free|delete|clean)", RegexOptions.IgnoreCase)]
    private static partial Regex CleanupFailedLine();
}
