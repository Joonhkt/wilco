using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Restore of a deleted VM, seen from its "VM deleted" page (pure core, tested): is a restore of this number running (launched from
///     here, from Backups or from another tab: task tracking knows it in every case), or has it just failed?
/// </summary>
public static class GuestGoneRestoreRules
{
    /// <summary>Proxmox restore task (qmrestore, vzrestore)?</summary>
    public static bool IsRestoreTask(string? type) => type is "qmrestore" or "vzrestore";

    /// <summary>Restores of this VM (same datacenter, same number), the most recent first.</summary>
    private static IEnumerable<TaskDto> Of(IEnumerable<TaskDto> tasks, string datacenterId, int vmId)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return tasks.Where(t => IsRestoreTask(t.Type) && t.EndpointKind == EndpointKind.Pve && t.DatacenterId == datacenterId && t.TargetId == id)
            .OrderByDescending(t => t.StartedAt);
    }

    /// <summary>
    ///     Finished tasks of this number (restore excluded: deletion of the VM, of its backups…) after <paramref name="since" /> (last reading of
    ///     the page's remains) and not yet read again: their backups may have changed, the page reads its remains again ("Restore the latest
    ///     backup" does not stay offered on a backup already erased). A task of a backup storage is recognized by its target "ct/N", "vm/N"
    ///     or N.
    /// </summary>
    public static IReadOnlyList<TaskDto> FinishedSince(IEnumerable<TaskDto> tasks, string datacenterId, int vmId, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return [.. tasks.Where(t => !IsRestoreTask(t.Type) && t.IsFinished && t.EndedAt >= since && t.DatacenterId == datacenterId
                                   && t.TargetId is { } target && (target == id || target.EndsWith('/' + id, StringComparison.Ordinal)))];
    }

    /// <summary>Most recent restore of this number (running or finished), null if there is none.</summary>
    public static TaskDto? Latest(IEnumerable<TaskDto> tasks, string datacenterId, int vmId) => Of(tasks, datacenterId, vmId).FirstOrDefault();

    /// <summary>Running restore of this number (the most recent one), null if there is none.</summary>
    public static TaskDto? Running(IEnumerable<TaskDto> tasks, string datacenterId, int vmId) =>
        Of(tasks, datacenterId, vmId).FirstOrDefault(t => !t.IsFinished);

    /// <summary>
    ///     Last restore of this number if it failed after <paramref name="since" /> (page opening) and none is running: the card turns red with
    ///     the reason. A more recent successful restore clears it (the VM is back).
    /// </summary>
    public static TaskDto? Failed(IEnumerable<TaskDto> tasks, string datacenterId, int vmId, DateTimeOffset since)
    {
        var latest = Of(tasks, datacenterId, vmId).FirstOrDefault();
        return latest is { State: TaskState.Error } failed && failed.EndedAt >= since ? failed : null;
    }

    /// <summary>
    ///     The last restore of this stopped VM did not finish and left it unusable: Proxmox still locks it "create", or it has no disk left (the old
    ///     one is erased before the new one is written). A restore refused before that leaves its disks: the VM may start.
    /// </summary>
    public static bool LeftUnusable(GuestDetailDto guest, IEnumerable<TaskDto> tasks)
    {
        ArgumentNullException.ThrowIfNull(guest);
        var g = guest.Summary;
        return g is { IsStopped: true, IsTemplate: false } && Latest(tasks, g.DatacenterId, g.VmId) is { IsFinished: true } last && !Succeeded(last)
               && (g.Lock == "create" || !guest.Disks.Any(d => d is { IsCdrom: false, IsCloudInit: false, IsUnused: false }));
    }

    /// <summary>
    ///     Last restore of this number finished without error after <paramref name="since" /> (page opening): the VM must exist again, the page
    ///     reads the inventory again to become its page again. Null if there is a more recent one running or failed.
    /// </summary>
    public static TaskDto? JustSucceeded(IEnumerable<TaskDto> tasks, string datacenterId, int vmId, DateTimeOffset since) =>
        Latest(tasks, datacenterId, vmId) is { IsFinished: true } done && Succeeded(done) && done.EndedAt >= since ? done : null;

    /// <summary>
    ///     Restore of this number still queued or being started (job "Restore of …", created when another one writes to the same storage, its
    ///     origin is the page of the VM being born): no Proxmox task yet, but the restore is launched. Null if there is none.
    /// </summary>
    public static JobDto? Queued(IEnumerable<JobDto> jobs, string datacenterId, int vmId) =>
        Jobs(jobs, datacenterId, vmId).FirstOrDefault(j => !j.IsFinished);

    /// <summary>Last restore job of this number failed or interrupted after <paramref name="since" />, with no more recent one running or succeeded.</summary>
    public static JobDto? FailedJob(IEnumerable<JobDto> jobs, string datacenterId, int vmId, DateTimeOffset since) =>
        Jobs(jobs, datacenterId, vmId).FirstOrDefault() is { State: JobState.Error or JobState.Interrupted } failed && failed.EndedAt >= since ? failed : null;

    /// <summary>Reason for the failure of a restore job: the message of its failed step, otherwise null.</summary>
    public static string? JobProblem(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.FirstOrDefault(s => s.State == JobState.Error)?.Message is { Length: > 0 } message ? message.Trim() : null;
    }

    private static IEnumerable<JobDto> Jobs(IEnumerable<JobDto> jobs, string datacenterId, int vmId)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var origin = AppLinks.Guest(datacenterId, vmId);
        return jobs.Where(j => j.Tool == ToolIds.GuestRestore && j.DatacenterId == datacenterId && j.Origin == origin).OrderByDescending(j => j.StartedAt);
    }

    /// <summary>The restore finished without error (success or warnings): the VM must exist again, the page reads the inventory again.</summary>
    public static bool Succeeded(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return TaskExitRules.Succeeded(task.State, task.ExitStatus);
    }
}
